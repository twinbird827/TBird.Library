using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TBird.Core;

namespace Netkeiba
{
	/// <summary>市場の勝率を出発点（init_score）に固定し、市場の間違いだけを学ぶ割安度モデルを学習する</summary>
	public static class STEP3Trainer
	{
		// 値は研究の Python（valuefeat.py の P）と同じ
		private const string Parameters = "objective=binary learning_rate=0.03 num_leaves=15 min_data_in_leaf=1000 feature_fraction=0.3 bagging_fraction=0.8 bagging_freq=1 lambda_l2=50 verbosity=-1 num_threads=8 seed=1";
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
				var odds = await conn.GetWinOddsAsync();

				MessageService.Debug("特徴量を作成します。");
				var history = new ValueHistory(races, ValueHistory.DefaultGapDays);
				var data = CreateData(history, races, odds);
				if (data.Rows.Length == 0) throw new InvalidOperationException("発走前オッズのあるレースがありません。");

				var validFrom = data.Rows[^1].Race.Date.AddYears(-1);
				var (model, gain, iterations) = Fit(data, data.Rows.Count(x => x.Race.Date <= validFrom), data.Rows.Length);
				using (model)
				{
					new ValueModel { Model = model.Text, Columns = ValueHistory.Columns, Edges = history.Edges, Regressions = history.Regressions }.Save();
				}

				MessageService.Debug($"学習行 {data.Rows.Length}\t反復数 {iterations}\t市場比の改善 {gain:F2}\tモデルを保存しました: {ValueModel.FilePath}");
				return gain;
			}
		}

		/// <summary>学習に使える行（開催日順）と、その特徴量・目的変数・出発点</summary>
		public record TrainingData(ValueRun[] Rows, float[] Matrix, float[] Labels, double[] Offsets)
		{
			public LightGbmModel.Rows Slice(int start, int end)
			{
				var columns = ValueHistory.Columns.Length;
				return new(Matrix.AsSpan(start * columns, (end - start) * columns), Labels.AsSpan(start, end - start), Offsets.AsSpan(start, end - start));
			}
		}

		/// <summary>全頭に発走前の単勝がある 5 頭以上のレースから、学習に使う行を作る</summary>
		public static TrainingData CreateData(ValueHistory history, ValueRace[] races, Dictionary<(string RaceId, int Umaban), double> odds)
		{
			var rows = new List<ValueRun>();
			foreach (var race in races.Where(x => Start <= x.Date && MinHorses <= x.Targets.Length).OrderBy(x => x.Date).ThenBy(x => x.RaceId, StringComparer.Ordinal))
			{
				var values = race.Targets.Select(x => odds.GetValueOrDefault((race.RaceId, x.Umaban))).ToArray();
				if (values.Any(x => x <= 0)) continue;
				race.Targets.Zip(ValueHistory.GetMarket(values)).ForEach(x => x.First.Market = x.Second);
				rows.AddRange(race.Targets);
			}

			var runs = rows.ToArray();
			return new(runs, history.CreateMatrix(runs), runs.Select(x => x.Finish == 1 ? 1f : 0f).ToArray(), runs.Select(x => RacePredictionExtension.Logit(x.Market)).ToArray());
		}

		/// <summary>[0, validStart) で学習し [validStart, end) の損失で反復数を決め、[0, end) で学習し直す</summary>
		public static (LightGbmModel Model, double Gain, int Iterations) Fit(TrainingData data, int validStart, int end)
		{
			var valid = data.Slice(validStart, end);
			var (tuned, iterations) = LightGbmModel.Train(Parameters, MaxIterations, data.Slice(0, validStart), valid);
			using (tuned)
			{
				var gain = GetGain(data, tuned, validStart, end);
				return (LightGbmModel.Train(Parameters, iterations, data.Slice(0, end)).Model, gain, iterations);
			}
		}

		/// <summary>[start, end) の行での、市場だけの予想からの対数損失の改善（1 頭あたり × 1e4）</summary>
		public static double GetGain(TrainingData data, LightGbmModel model, int start, int end)
		{
			static double Loss(float label, double z) => Math.Log(1 + Math.Exp(z)) - label * z;

			var scores = model.Predict(data.Slice(start, end).Data, ValueHistory.Columns.Length);
			return scores.Select((x, i) => Loss(data.Labels[start + i], data.Offsets[start + i]) - Loss(data.Labels[start + i], data.Offsets[start + i] + x)).Average() * 1e4;
		}
	}
}
