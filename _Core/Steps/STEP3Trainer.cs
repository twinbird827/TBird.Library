using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TBird.Core;

namespace Netkeiba
{
	/// <summary>市場の勝率を出発点（init_score）に固定し、市場の間違いだけを、レースの中でどの馬が勝つか（softmax）で学ぶ割安度モデルを学習する</summary>
	public static class STEP3Trainer
	{
		// 値は研究の Python（valuefeat.py の P）と同じ
		private const string Parameters = "learning_rate=0.03 num_leaves=15 min_data_in_leaf=1000 feature_fraction=0.3 bagging_fraction=0.8 bagging_freq=1 lambda_l2=50 verbosity=-1 num_threads=8 seed=1";
		private const int MaxIterations = 1000;

		// 発走前オッズがあるのは 2010 年以降
		private static readonly DateTime Start = new(2010, 1, 1);
		private const int MinHorses = 5;

		/// <returns>直近 1 年の検証での、市場だけの予想からの対数損失の改善（1 頭あたり × 1e4）</returns>
		public static async Task<double> TrainAsync()
		{
			using (var conn = AppUtil.CreateSQLiteControl())
			{
				// STEP2 を通らずに旧 BLOB を列ずれのまま学習しないよう、BLOB 長の不一致も未作成と同じに扱う
				if (!await conn.ExistsModelTableAsync() || !await conn.IsModelBlobLengthCurrentAsync())
				{
					throw new InvalidOperationException("教育用データが作成されていません。");
				}

				MessageService.Debug("学習に使うレースを読み込みます。");
				var races = await conn.GetValueRacesAsync(DateTime.Now);
				var odds = await conn.GetRaceOddsAsync();

				MessageService.Debug("特徴量を作成します。");
				var history = new ValueHistory(races, ValueHistory.DefaultGapDays);
				var data = CreateData(history, races, odds);
				if (data.Rows.Length == 0) throw new InvalidOperationException("発走前オッズのあるレースがありません。");

				var validFrom = data.Rows[^1].Race.Date.AddYears(-1);
				var (models, gain, iterations) = Fit(data, data.Rows.Count(x => x.Race.Date <= validFrom), data.Rows.Length);
				using (var drift = FitDrift(data, data.Rows.Length))
				{
					new ValueModel { Models = models, Drift = drift.Text, Columns = ValueHistory.Columns, Edges = history.Edges, Regressions = history.Regressions }.Save();
				}

				MessageService.Debug($"学習行 {data.Rows.Length}\t反復数 {string.Join(", ", iterations)}\t市場比の改善 {gain:F2}\tモデルを保存しました: {ValueModel.FilePath}");
				return gain;
			}
		}

		/// <summary>学習に使える行（開催日順）と、その特徴量・目的変数・出発点・レースの番号</summary>
		public record TrainingData(ValueRun[] Rows, float[] Matrix, float[] Labels, double[] Offsets, int[] Races)
		{
			public LightGbmModel.Rows Slice(int start, int end)
			{
				var columns = ValueHistory.Columns.Length;
				return new(Matrix.AsSpan(start * columns, (end - start) * columns), Labels.AsSpan(start, end - start), Offsets.AsSpan(start, end - start), Races.AsSpan(start, end - start));
			}
		}

		/// <summary>全頭に発走前の単勝がある 5 頭以上のレースから、学習に使う行を作る</summary>
		public static TrainingData CreateData(ValueHistory history, ValueRace[] races, Dictionary<string, RaceOdds> odds)
		{
			var rows = new List<ValueRun>();
			var labels = new List<float>();
			var numbers = new List<int>();
			foreach (var race in races.Where(x => Start <= x.Date && MinHorses <= x.Targets.Length).OrderBy(x => x.Date).ThenBy(x => x.RaceId, StringComparer.Ordinal))
			{
				if (!odds.TryGetValue(race.RaceId, out var raceOdds)) continue;
				var values = race.Targets.Select(x => raceOdds.Get(RaceOdds.Now, 1, x.Umaban).Low).ToArray();
				if (values.Any(double.IsNaN)) continue;
				race.Odds = raceOdds;
				race.Targets.Zip(ValueHistory.GetMarket(values)).ForEach(x => x.First.Market = x.Second);
				// softmax の勝率はレース内で合計 1 なので、同着の 1 着は頭数で割って目的変数も合計 1 にする
				var winners = race.Targets.Count(x => x.Finish == 1);
				labels.AddRange(race.Targets.Select(x => x.Finish == 1 ? 1f / winners : 0f));
				// 追加する前の行数は、レースごとに違う番号になる
				numbers.AddRange(Enumerable.Repeat(rows.Count, race.Targets.Length));
				rows.AddRange(race.Targets);
			}

			var runs = rows.ToArray();
			return new(runs, history.CreateMatrix(runs), labels.ToArray(), runs.Select(x => Math.Log(x.Market)).ToArray(), numbers.ToArray());
		}

		/// <summary>seed 1〜3 のそれぞれで、[0, validStart) で学習し [validStart, end) の損失で反復数を決め、[0, end) で学習し直す</summary>
		/// <returns>3 本のモデル文字列、3 本の出力を平均した予想の改善（GetGain）、3 本の反復数</returns>
		public static (string[] Models, double Gain, int[] Iterations) Fit(TrainingData data, int validStart, int end)
		{
			var models = new List<string>();
			var scores = new List<double[]>();
			var iterations = new List<int>();
			for (var seed = 1; seed <= 3; seed++)
			{
				var parameters = "objective=custom " + Parameters.Replace("seed=1", $"seed={seed}");
				var valid = data.Slice(validStart, end);
				var (tuned, best) = LightGbmModel.Train(parameters, MaxIterations, data.Slice(0, validStart), valid);
				using (tuned)
				{
					scores.Add(tuned.Predict(valid.Data, ValueHistory.Columns.Length));
				}
				using var model = LightGbmModel.Train(parameters, best, data.Slice(0, end)).Model;
				models.Add(model.Text);
				iterations.Add(best);
			}
			return (models.ToArray(), GetGain(data, RacePredictionExtension.AverageScores(scores.ToArray()), validStart), iterations.ToArray());
		}

		/// <summary>発走 10 分前から確定までの変化 log(確定の勝率 ÷ 今回の市場の勝率) の回帰を、[0, end) で学習する</summary>
		/// <remarks>反復数は固定する（2016〜2026 年のどの年も、早期終了がほぼ上限の 1,000 回になった）</remarks>
		public static LightGbmModel FitDrift(TrainingData data, int end)
		{
			var sums = data.Rows.Take(end).Select(x => x.Race).Distinct().ToDictionary(x => x, x => x.Targets.Sum(t => 1 / t.Odds));
			// 確定オッズが 1 頭でも欠けたレースは、合計が NaN になって全頭が除かれる
			var drifts = data.Rows.Take(end).Select(x => (float)Math.Log(1 / x.Odds / sums[x.Race] / x.Market)).ToArray();
			var rows = Enumerable.Range(0, end).Where(i => !float.IsNaN(drifts[i])).ToArray();
			var matrix = ValueMarket.CreateDriftMatrix(data.Matrix, data.Rows.Select(x => x.Market).ToArray(), rows);
			return LightGbmModel.Train("objective=regression " + Parameters, MaxIterations, new(matrix, rows.Select(i => drifts[i]).ToArray())).Model;
		}

		/// <summary>start 行目からの出力 scores の、市場だけの予想からの対数損失の改善（1 頭あたり × 1e4）</summary>
		/// <param name="start">レースの先頭の行</param>
		public static double GetGain(TrainingData data, double[] scores, int start)
		{
			static double Loss(float label, double p) => -(label * Math.Log(p) + (1 - label) * Math.Log(1 - p));

			var offsets = data.Offsets.AsSpan(start, scores.Length).ToArray();
			var races = data.Races.AsSpan(start, scores.Length);
			var before = RacePredictionExtension.Softmax(offsets, races);
			var after = RacePredictionExtension.Softmax(offsets.Zip(scores, (x, y) => x + y).ToArray(), races);
			return before.Select((p, i) => Loss(data.Labels[start + i], p) - Loss(data.Labels[start + i], after[i])).Average() * 1e4;
		}
	}
}
