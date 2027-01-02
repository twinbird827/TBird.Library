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
		private static string GetParameters(int minLeaf) => $"learning_rate=0.03 num_leaves=15 min_data_in_leaf={minLeaf} feature_fraction=0.3 bagging_fraction=0.8 bagging_freq=1 lambda_l2=50 verbosity=-1 num_threads=8";
		private const int MinLeaf = 1000;
		private const int MaxIterations = 1000;

		// 発走前オッズがあるのは 2010 年以降
		private static readonly DateTime Start = new(2010, 1, 1);
		private const int MinHorses = 5;

		// 最初の年のモデルにも 6 年分の行が残るよう、組は 2016 年から使う
		private const int PairStartYear = 2016;
		// 組の行は 1 頭ごとの約 4 倍あるので、葉の行数の下限も増やす。値は研究の Python（pairvalue.py の MIN_LEAF）と同じ
		public const int PairMinLeaf = 7000;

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
				TrainingData? data = CreateData(history, races, odds);
				if (data.Rows.Length == 0) throw new InvalidOperationException("発走前オッズのあるレースがありません。");

				var validFrom = data.Rows[^1].Race.Date.AddYears(-1);
				var (models, gain, iterations) = Fit(data, data.Rows.Count(x => x.Race.Date <= validFrom), data.Rows.Length);
				using var drift = FitDrift(data, data.Rows.Length);
				MessageService.Debug($"学習行 {data.Rows.Length}\t反復数 {string.Join(", ", iterations)}\t市場比の改善 {gain:F2}");

				var folds = ValueFolds.Load(GetParameters(MinLeaf));
				var (start, rates, values) = PredictFolds(data, folds, folds.Save);
				var pairs = CreatePairData(history, data, start, rates, values);
				// 1 頭ごとの行列は約 1.7 GB あり、組の学習の間も残すとメモリの最大値が増える
				data = null;

				var (pairModels, pairGain, pairIterations) = Fit(pairs.Data, pairs.Dates.Count(x => x <= validFrom), pairs.Dates.Length, PairMinLeaf);
				using var pairDrift = FitPairDrift(pairs, pairs.Dates.Length);
				MessageService.Debug($"組の学習行 {pairs.Dates.Length}\t反復数 {string.Join(", ", pairIterations)}\t市場比の改善 {pairGain:F2}");

				new ValueModel
				{
					Models = models,
					Drift = drift.Text,
					Columns = ValueHistory.Columns,
					Edges = history.Edges,
					Regressions = history.Regressions,
					PairModels = pairModels,
					PairDrift = pairDrift.Text,
					PairColumns = ValuePair.Columns,
				}.Save();
				MessageService.Debug($"モデルを保存しました: {ValueModel.FilePath}");
				return gain;
			}
		}

		/// <summary>学習に使える行（開催日順。組の学習では空）と、その特徴量・目的変数・出発点・レースの番号</summary>
		public record TrainingData(ValueRun[] Rows, float[] Matrix, float[] Labels, double[] Offsets, int[] Races)
		{
			public int Columns => Matrix.Length / Labels.Length;

			public LightGbmModel.Rows Slice(int start, int end) =>
				new(Matrix.AsSpan(start * Columns, (end - start) * Columns), Labels.AsSpan(start, end - start), Offsets.AsSpan(start, end - start), Races.AsSpan(start, end - start));
		}

		/// <summary>組の学習の行と、行ごとの 10 分前から確定までの変化（確定の馬連が欠けたレースは欠損）・開催日</summary>
		public record PairData(TrainingData Data, float[] Drifts, DateTime[] Dates);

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
		public static (string[] Models, double Gain, int[] Iterations) Fit(TrainingData data, int validStart, int end, int minLeaf = MinLeaf)
		{
			var models = new List<string>();
			var scores = new List<double[]>();
			var iterations = new List<int>();
			for (var seed = 1; seed <= 3; seed++)
			{
				var parameters = $"objective=custom {GetParameters(minLeaf)} seed={seed}";
				var valid = data.Slice(validStart, end);
				var (tuned, best) = LightGbmModel.Train(parameters, MaxIterations, data.Slice(0, validStart), valid);
				using (tuned)
				{
					scores.Add(tuned.Predict(valid.Data, data.Columns));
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
			return TrainDrift(new(matrix, rows.Select(i => drifts[i]).ToArray()), MinLeaf);
		}

		/// <summary>馬連の、発走 10 分前から確定までの変化の回帰を、[0, end) で学習する</summary>
		public static LightGbmModel FitPairDrift(PairData pairs, int end)
		{
			var columns = pairs.Data.Columns;
			var rows = Enumerable.Range(0, end).Where(i => !float.IsNaN(pairs.Drifts[i])).ToArray();
			var matrix = new float[rows.Length * columns];
			for (var i = 0; i < rows.Length; i++) pairs.Data.Matrix.AsSpan(rows[i] * columns, columns).CopyTo(matrix.AsSpan(i * columns));
			return TrainDrift(new(matrix, rows.Select(i => pairs.Drifts[i]).ToArray()), PairMinLeaf);
		}

		private static LightGbmModel TrainDrift(LightGbmModel.Rows rows, int minLeaf) =>
			LightGbmModel.Train($"objective=regression {GetParameters(minLeaf)} seed=1", MaxIterations, rows).Model;

		/// <summary>2016 年からの各年の行の勝率と割安度を、前年までの行で学習したモデルで出す。モデルは folds に無い年だけ学習し、1 年ごとに save を呼ぶ</summary>
		/// <remarks>組の列に最終モデルの予測を使うと、学習で見た行だけ当たりすぎた値になる</remarks>
		/// <returns>最初の行の位置と、その行からの勝率・割安度</returns>
		public static (int Start, double[] Rates, double[] Values) PredictFolds(TrainingData data, ValueFolds folds, Action save)
		{
			int Until(int year) => data.Rows.Count(x => x.Race.Date.Year < year);

			var first = Until(PairStartYear);
			var markets = data.Rows.Select(x => x.Market).ToArray();
			var (scores, drifts) = (new List<double>(), new List<double>());
			foreach (var year in data.Rows.Skip(first).Select(x => x.Race.Date.Year).Distinct())
			{
				var (start, end) = (Until(year), Until(year + 1));
				if (!folds.Years.TryGetValue(year, out var fold))
				{
					MessageService.Debug($"{year} 年の組の列に使うモデルを学習します。");
					using var trained = FitDrift(data, start);
					folds.Years[year] = fold = new(Fit(data, Until(year - 1), start).Models, trained.Text);
					save();
				}

				scores.AddRange(RacePredictionExtension.AverageScores(fold.Models.Select(x =>
				{
					using var model = new LightGbmModel(x);
					return model.Predict(data.Slice(start, end).Data, data.Columns);
				}).ToArray()));
				using var drift = new LightGbmModel(fold.Drift);
				drifts.AddRange(drift.Predict(ValueMarket.CreateDriftMatrix(data.Matrix, markets, Enumerable.Range(start, end - start).ToArray()), data.Columns + 1));
			}

			var (rates, values) = RacePredictionExtension.GetValues(data.Offsets[first..], scores.ToArray(), drifts.ToArray(), data.Races.AsSpan(first));
			return (first, rates, values);
		}

		/// <summary>data の start 行目からのレースから、組の学習に使う行を作る。馬連が欠けたレースと、当たりの組が 1 組も行に残らないレースは外す</summary>
		/// <param name="rates">start 行目からの、その行を学習に使っていないモデルの勝率</param>
		/// <param name="values">rates と同じ行の割安度</param>
		public static PairData CreatePairData(ValueHistory history, TrainingData data, int start, double[] rates, double[] values)
		{
			var heads = new List<int>();
			for (var row = start; row < data.Rows.Length; row += data.Rows[row].Race.Targets.Length) heads.Add(row);

			var races = heads.AsParallel().AsOrdered().Select(row =>
			{
				var race = data.Rows[row].Race;
				var (from, to) = (row - start, row - start + race.Targets.Length);
				var pairs = ValuePair.Create(history, race, rates[from..to], values[from..to], data.Slice(row, row + race.Targets.Length).Data);
				var drifts = ValuePair.GetMarket(race, pairs.Pairs, RaceOdds.Final).Zip(pairs.Market, (x, y) => (float)Math.Log(x / y)).ToArray();
				return (race.Date, Rows: pairs, Labels: GetPairLabels(race, pairs.Pairs), Drifts: drifts);
			}).Where(x => x.Labels.Any(y => 0 < y)).ToArray();

			var matrix = new float[races.Sum(x => x.Rows.Matrix.Length)];
			var at = 0;
			foreach (var race in races)
			{
				race.Rows.Matrix.CopyTo(matrix, at);
				at += race.Rows.Matrix.Length;
			}
			return new(
				new([], matrix, races.SelectMany(x => x.Labels).ToArray(), races.SelectMany(x => x.Rows.Market.Select(m => Math.Log(m))).ToArray(), races.SelectMany((x, i) => Enumerable.Repeat(i, x.Labels.Length)).ToArray()),
				races.SelectMany(x => x.Drifts).ToArray(),
				races.SelectMany(x => Enumerable.Repeat(x.Date, x.Labels.Length)).ToArray());
		}

		/// <summary>組ごとの目的変数。当たりの組で 1 を分け合い、当たりの馬が行に無ければ全部 0</summary>
		private static float[] GetPairLabels(ValueRace race, (int A, int B)[] pairs)
		{
			// 1 着同着のときは 1 着どうしの組だけが当たりで、1 着と 2 着の組は当たらない
			var second = 1 < race.Runs.Count(x => x.Finish == 1) ? 1 : 2;
			var hits = pairs.Select(x => (A: race.Targets[x.A].Finish, B: race.Targets[x.B].Finish))
				.Select(x => Math.Min(x.A, x.B) == 1 && Math.Max(x.A, x.B) == second)
				.ToArray();
			var count = hits.Count(x => x);
			return hits.Select(x => x ? 1f / count : 0f).ToArray();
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
