using MathNet.Numerics.Statistics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TBird.Core;

namespace Netkeiba.Models
{
	/// <summary>割安度モデルの特徴量を、過去の走を開催日順に流しながら作る。学習と予想の両方がここを通る</summary>
	/// <remarks>式は docs/research/netkeiba-outrate.md 8 節（48 列）と plan-netkeiba-value-model（期待との差）、docs/research/netkeiba-value-hype.md（急変）、ValueMarket（発走前の市場）、docs/research/netkeiba-value-season.md（季節と相手の次走）。列の順は LightGBM の feature_fraction の結果を変えるので並べ替えない</remarks>
	public class ValueHistory
	{
		/// <summary>予想時の DB が持つのは金曜の weekly までの結果なので、学習でも直前の走を同じだけ見ない</summary>
		public const int DefaultGapDays = 3;

		// 市場の勝率に直す指数。FinalPower は 2010〜2019 年、PrePower は 2016〜2019 年の結果で 1 着の対数尤度が最大の値
		private const double FinalPower = 1.0101548;
		private const double PrePower = 1.0544380;

		private const int LayoffDays = 70;
		private const int ShortGapDays = 7;
		private const int NearDistance = 200;
		private const int MinJockeyRides = 30;
		private const int HeadToHeadDays = 730;
		// 大差の負けが 1 回あるだけで差が決まらないよう、1 回のタイム差をこの秒数で切る
		private const double MaxTimeGap = 3;
		// 2010 年より前の追切は空の行なので、値が欠損か全頭同じ中央の値になり、2010 年以降の追切の集計に混ざる
		private static readonly DateTime EdgeStart = new(2010, 1, 1);
		private static readonly DateTime EdgeEnd = new(2016, 1, 1);

		private const string RegressionParameters = "objective=regression learning_rate=0.03 num_leaves=15 min_data_in_leaf=1000 feature_fraction=1.0 bagging_fraction=0.8 bagging_freq=1 lambda_l2=50 verbosity=-1 num_threads=8 seed=1";
		private const int RegressionIterations = 300;
		private const int RegressionColumns = 4;

		// t_model の列に足す生の値。GetAdded が返す順
		private static readonly string[][] AddedGroups =
		[
			["JockeyRides", "JockeyRides365"],
			["RivalMet", "RivalBeatenAll", "RivalWinRate"],
			["Runs60", "Runs90", "ShortGap5"],
			["PeakIdxGap", "RunsSinceTop3", "DaysSinceTop3"],
			["AgeRaceRank"],
			["RunsSinceWin", "Top3Rate"],
			["SameSurfaceRuns", "SameDistRuns"],
			["JockeyTop3Diff"],
			["TrainerRuns30", "TrainerTop3Rate30"],
			["Surface", "LayoffRun", "FreshRuns", "FreshTop3Rate"],
			["CleanFinishPct5", "Trouble5"],
			["Month", "MareOnly"],
			["BeatenByNextPos", "BeatenByNextTop3", "BeatenByNextCount", "RivalNextPos", "RivalNextTop3", "RivalNextCount"],
		];
		// 相手の次走の列は、順位の列を作らない形で効果を測ってある。ほかは、レース内で全頭同じ値か、それ自体がレース内の順位
		private static readonly string[] NoRank =
		[
			"Surface", "AgeRaceRank", "Month", "MareOnly",
			"BeatenByNextPos", "BeatenByNextTop3", "BeatenByNextCount", "RivalNextPos", "RivalNextTop3", "RivalNextCount",
		];

		private static readonly string[] Kinds = ["1着", "3着内", "着順", "勝ち馬差", "条件基準差", "上がり", "前半位置"];
		// 1着・3着内 の見込みはオッズから直接決まり、残りは回帰で出す
		private const int DirectKinds = 2;
		private const int EntityKinds = 5;
		private static readonly string[] HorseAggregates = ["直近", "近5走", "全走", "同芝ダ", "同距離帯"];

		private static readonly (string Name, Func<ValueRun, Keys, (string, string, int, int)> Key)[] Entities =
		[
			("騎手", (x, k) => (x.Jockey, "", 0, 0)),
			("騎手×場", (x, k) => (x.Jockey, x.Race.Place, 0, 0)),
			("騎手×芝ダ", (x, k) => (x.Jockey, "", k.Surface, 0)),
			("騎手×調教師", (x, k) => (x.Jockey, x.Trainer, 0, 0)),
			("調教師", (x, k) => (x.Trainer, "", 0, 0)),
			("調教師×休明", (x, k) => (x.Trainer, "", k.Layoff, 0)),
			("調教師×芝ダ", (x, k) => (x.Trainer, "", k.Surface, 0)),
			("馬主", (x, k) => (x.Owner, "", 0, 0)),
			("生産者", (x, k) => (x.Breeder, "", 0, 0)),
			("生産者×休明", (x, k) => (x.Breeder, "", k.Layoff, 0)),
			("生産者×芝ダ", (x, k) => (x.Breeder, "", k.Surface, 0)),
			("父", (x, k) => (x.Sire, "", 0, 0)),
			("父×芝ダ", (x, k) => (x.Sire, "", k.Surface, 0)),
			("父×距離", (x, k) => (x.Sire, "", k.Surface, k.Distance)),
			("父×馬場", (x, k) => (x.Sire, x.Race.Condition, k.Surface, 0)),
			("父×休明", (x, k) => (x.Sire, "", k.Layoff, 0)),
			("父×新馬", (x, k) => (x.Sire, "", k.Debut, 0)),
			("母父", (x, k) => (x.DamSire, "", 0, 0)),
			("母父×芝ダ", (x, k) => (x.DamSire, "", k.Surface, 0)),
			("枠×コース", (x, k) => (x.Race.Place, "", k.Surface * 10 + k.Gate, x.Race.Distance)),
			("生産者×距離", (x, k) => (x.Breeder, "", k.Surface, k.Distance)),
			("生産者×新馬", (x, k) => (x.Breeder, "", k.Debut, 0)),
			("生産者×場", (x, k) => (x.Breeder, x.Race.Place, 0, 0)),
			("生産者×調教師", (x, k) => (x.Breeder, x.Trainer, 0, 0)),
			("生産者×父", (x, k) => (x.Breeder, x.Sire, 0, 0)),
			("月×性", (x, k) => ("", "", x.Race.Date.Month, k.Gender)),
		];

		// 「条件ごとの期待との差」を集計する生の値の列
		private static readonly string[] ConditionNames =
		[
			"RestDays", "RestDaysN1Rank", "RestDaysN2Rank", "RestDaysN3Rank", "RestDaysN4", "RestDaysN5", "DaysAgoN2Rank", "DaysAgoN3Rank", "DaysAgoN4Rank", "DaysAgoN5",
			"RaceCount",
			"Age", "AgeRank", "Gender",
			"Wakuban",
			"SurfaceChange", "DistanceDiff", "DistanceDiffRank", "DistanceFromLast", "DistanceFromLastRank",
			"PurchasePrice",
			"JockeyWeight", "Weight", "WeightDiff", "WeightDiffRank",
			"GradeChange",
			"Tuka", "PaceAdvantage", "FrontCount", "TukaOrder", "LoneFront", "TukaPace",
			"OikiriAdjustedTime5Rank", "OikiriRating", "OikiriAdaptationRank", "OikiriTimeRatingRank", "OikiriTotalScoreZScore",
			"JockeyChange",
			"JockeyRides", "JockeyRides365", "JockeyRidesRank", "JockeyRides365Rank",
			"Runs60", "Runs90", "ShortGap5", "Runs60Rank", "Runs90Rank", "ShortGap5Rank",
			"AgeRaceRank",
			"SameSurfaceRuns", "SameDistRuns", "SameSurfaceRunsRank", "SameDistRunsRank",
			"TrainerRuns30", "TrainerRuns30Rank",
			"Surface", "LayoffRun", "LayoffRunRank", "FreshRuns", "FreshRunsRank",
			"Trouble5", "Trouble5Rank",
		];

		private static readonly string[] FeatureNames = OptimizedHorseFeatures.GetFeaturesNames();
		private static readonly string[] AddedNames = AddedGroups.SelectMany(g => g.Concat(g.Except(NoRank).Select(x => x + "Rank"))).ToArray();
		private static readonly string[] AddedBase = AddedGroups.SelectMany(g => g).ToArray();
		private static readonly (int Index, bool Rank)[] AddedSources = AddedNames
			.Select(x => Array.IndexOf(AddedBase, x) is var i && 0 <= i ? (i, false) : (Array.IndexOf(AddedBase, x[..^"Rank".Length]), true))
			.ToArray();

		/// <summary>特徴量の列名（学習の列順）</summary>
		public static string[] Columns { get; } =
		[
			.. FeatureNames,
			.. AddedNames,
			.. Kinds.SelectMany(k => HorseAggregates.SelectMany(a => new[] { $"差_馬_{k}_{a}", $"差_馬_{k}_{a}_順位" })),
			.. Entities.SelectMany(e => Kinds.Take(EntityKinds).Select(k => $"差_{e.Name}_{k}")),
			.. ConditionNames.Select(c => $"差_条件_{c}"),
			"急変_前走", "急変_近5走", "急変_前走_順位", "急変_近5走_順位",
			.. ValueMarket.Columns,
		];

		private static readonly int[] ConditionIndexes = ConditionNames.Select(x => Array.IndexOf(Columns, x)).ToArray();
		private static readonly bool[] OikiriConditions = ConditionNames.Select(x => x.StartsWith("Oikiri", StringComparison.Ordinal)).ToArray();
		private static readonly int AgeIndex = Array.IndexOf(FeatureNames, "Age");
		private static readonly int GenderIndex = Array.IndexOf(FeatureNames, "Gender");
		private static readonly int RestDaysIndex = Array.IndexOf(FeatureNames, "RestDays");
		private static readonly int RaceCountIndex = Array.IndexOf(FeatureNames, "RaceCount");

		private readonly ValueRace[] _races;
		private readonly int _gapDays;

		private int _nextRun;
		private readonly Dictionary<string, List<ValueRun>> _horses = [];
		private readonly Dictionary<string, Rides> _jockeys = [];
		private readonly Dictionary<string, Rides> _trainers = [];

		private int _nextResidual;
		private readonly Dictionary<string, HorseResiduals> _horseResiduals = [];
		private readonly Dictionary<(string, string, int, int), double[]>[] _entities = Entities.Select(_ => new Dictionary<(string, string, int, int), double[]>()).ToArray();
		private readonly Dictionary<double, (double Win, double Expected)>[] _conditions = ConditionNames.Select(_ => new Dictionary<double, (double, double)>()).ToArray();

		/// <param name="races">過去の走に使う全レース</param>
		/// <param name="gapDays">対象日の前日までに加えて、過去の走に使わない日数</param>
		/// <param name="model">予想時は保存したモデルを渡し、区切り・回帰を使う。null なら races から作る</param>
		public ValueHistory(IEnumerable<ValueRace> races, int gapDays, ValueModel? model = null)
		{
			_races = races.OrderBy(x => x.Date).ThenBy(x => x.RaceId, StringComparer.Ordinal).ToArray();
			_gapDays = gapDays;

			foreach (var day in _races.Where(x => 0 < x.Targets.Length).GroupBy(x => x.Date))
			{
				AdvanceRuns(day.Key);
				Parallel.ForEach(day, SetAdded);
			}

			var targets = _races.SelectMany(x => x.Targets).ToArray();
			Edges = model?.Edges ?? CreateEdges(targets);
			targets.ForEach(SetBins);

			_races.ForEach(SetExpected);
			var actuals = GetActuals();
			Regressions = model?.Regressions ?? CreateRegressions(targets, actuals);
			SetResiduals(targets, actuals);

			// 予想では区切った後の値しか使わない。常駐中に行列を持ち続けない
			if (model != null) targets.ForEach(x => x.Features = null);
		}

		/// <summary>条件の列ごとの区切り（ValueModel.Edges）</summary>
		public double[]?[] Edges { get; }

		/// <summary>年ごとの見込みの回帰（ValueModel.Regressions）</summary>
		public Dictionary<int, string[]> Regressions { get; }

		/// <summary>rows の特徴量を rows の順に並べた行優先の行列を返す。集計は後戻りできないので、1 つのインスタンスで 1 回だけ呼ぶ</summary>
		public float[] CreateMatrix(ValueRun[] rows)
		{
			if (0 < _nextResidual) throw new InvalidOperationException("集計を流し終えています。");

			var matrix = new float[rows.Length * Columns.Length];
			var positions = rows.Select((x, i) => (x, i)).ToDictionary(x => x.x, x => x.i);
			foreach (var day in rows.Select(x => x.Race).Distinct().GroupBy(x => x.Date).OrderBy(x => x.Key))
			{
				AdvanceResiduals(day.Key);
				Parallel.ForEach(day, race =>
				{
					var values = GetValues(race);
					race.Targets.ForEach((x, i) =>
					{
						if (positions.TryGetValue(x, out var row)) values[i].CopyTo(matrix, row * Columns.Length);
					});
				});
			}
			return matrix;
		}

		/// <summary>出馬表 1 レースの特徴量を race.Targets の順に返す</summary>
		public float[][] GetFeatures(ValueRace race)
		{
			// 集計から後の走を引けないので、対象レース自身や翌日以降の結果を混ぜた予想を返さない
			if (0 < _races.Length && race.Date.AddDays(-_gapDays) <= _races[^1].Date)
			{
				throw new InvalidOperationException($"{race.Date:yyyy/MM/dd} より後の結果を読み込んでいるため予想できません。");
			}

			AdvanceRuns(race.Date);
			AdvanceResiduals(race.Date);
			foreach (var run in race.Targets.Where(x => x.Owner.Length == 0))
			{
				run.Owner = _horses.TryGetValue(run.Horse, out var past) ? past[^1].Owner : run.UmaOwner;
			}
			SetAdded(race);
			race.Targets.ForEach(SetBins);
			// 出馬表の Odds は確定オッズでなく今回のオッズ
			race.Targets.Zip(GetMarket(race.Targets.Select(x => x.Odds))).ForEach(x => x.First.Market = x.Second);
			return GetValues(race);
		}

		/// <summary>race の組ごとの、共通の相手とのタイム差と相手の数、直接対戦のタイム差と回数。差は「相手 − 自分」の秒を馬 A − 馬 B で比べた値で、正なら A が速い</summary>
		/// <param name="pairs">race.Targets の位置の組。A は B より馬番が小さい</param>
		public (double CommonGap, int CommonCount, double DirectGap, int DirectCount)[] GetHeadToHeads(ValueRace race, (int A, int B)[] pairs)
		{
			// 学習では対象日より後の走も _horses に入っているので、開催日で絞る
			var from = race.Date.AddDays(-HeadToHeadDays);
			var meets = race.Targets.Select(x =>
			{
				var results = new Dictionary<string, (double Sum, int Count)>();
				foreach (var run in _horses.GetValueOrDefault(x.Horse) ?? [])
				{
					if (run.Race.Date < from || !IsPast(run.Race, race.Date) || run.Race.Jump || !(0 < run.Time)) continue;
					foreach (var other in run.Race.Runs)
					{
						if (ReferenceEquals(other, run) || !(0 < other.Time)) continue;
						var sums = results.GetValueOrDefault(other.Horse);
						results[other.Horse] = (sums.Sum + Math.Clamp(other.Time - run.Time, -MaxTimeGap, MaxTimeGap), sums.Count + 1);
					}
				}
				return results;
			}).ToArray();

			return pairs.Select(p =>
			{
				var (sum, count) = (0d, 0);
				foreach (var (horse, a) in meets[p.A])
				{
					if (!meets[p.B].TryGetValue(horse, out var b)) continue;
					sum += a.Sum / a.Count - b.Sum / b.Count;
					count++;
				}
				var direct = meets[p.A].GetValueOrDefault(race.Targets[p.B].Horse);
				return (count == 0 ? double.NaN : sum / (count + 5), count, direct.Count == 0 ? double.NaN : direct.Sum / (direct.Count + 5), direct.Count);
			}).ToArray();
		}

		/// <summary>発走前のオッズを、レース内で合計 1 の市場の勝率にする</summary>
		public static double[] GetMarket(IEnumerable<double> odds) => GetMarket(odds, PrePower);

		private static double[] GetMarket(IEnumerable<double> odds, double power)
		{
			var inverses = odds.Select(x => Math.Pow(1 / x, power)).ToArray();
			var sum = inverses.Sum();
			return inverses.Select(x => x / sum).ToArray();
		}

		/// <summary>1 レースの市場の勝率から、売れ方（log(勝率) − レース内の平均）を出す。1 頭でも欠損なら全頭欠損</summary>
		private static double[] GetPopularity(IEnumerable<double> market)
		{
			var logs = market.Select(x => Math.Log(x)).ToArray();
			var mean = ArrayStatistics.Mean(logs);
			return logs.Select(x => x - mean).ToArray();
		}

		private bool IsPast(ValueRace race, DateTime date) => race.Date < date.AddDays(-_gapDays);

		private void AdvanceRuns(DateTime date)
		{
			for (; _nextRun < _races.Length && IsPast(_races[_nextRun], date); _nextRun++)
			{
				foreach (var run in _races[_nextRun].Runs)
				{
					GetOrAdd(_horses, run.Horse).Add(run);
					GetOrAdd(_jockeys, run.Jockey).Add(run);
					GetOrAdd(_trainers, run.Trainer).Add(run);
				}
			}
		}

		private void SetAdded(ValueRace race)
		{
			var opponents = race.Runs.Select((x, i) => (x.Horse, i)).ToDictionary(x => x.Horse, x => x.i);
			var ages = race.Targets.Select(x => (double)x.Features.NotNull()[AgeIndex]).ToArray();
			var values = race.Targets.Select((x, i) => GetAdded(x, GetRank(ages[i], ages), opponents)).ToArray();
			var columns = AddedSources.Select(s => values.Select(x => x[s.Index]).ToArray()).ToArray();
			race.Targets.ForEach((x, i) => x.Added = columns.Select((c, j) => (float)(AddedSources[j].Rank ? GetRank(c[i], c) : c[i])).ToArray());
		}

		private double[] GetAdded(ValueRun run, double ageRank, Dictionary<string, int> opponents)
		{
			var (race, date) = (run.Race, run.Race.Date);
			var jockey = _jockeys.GetValueOrDefault(run.Jockey) ?? new Rides();
			var trainer = _trainers.GetValueOrDefault(run.Trainer) ?? new Rides();
			var trainer30 = trainer.Since(date.AddDays(-30));
			var surface = race.Jump ? double.NaN : race.Grass ? 1 : 0;
			var mareOnly = race.Targets.All(x => x.Features.NotNull()[GenderIndex] == 0) ? 1 : 0;

			if (!_horses.TryGetValue(run.Horse, out var past))
			{
				var nan = double.NaN;
				return
				[
					jockey.Count, jockey.Since(date.AddDays(-365)).Count,
					nan, nan, nan,
					nan, nan, nan,
					nan, nan, nan,
					ageRank,
					nan, nan,
					nan, nan,
					nan,
					trainer30.Count, trainer30.Rate,
					surface, nan, nan, nan,
					nan, nan,
					date.Month, mareOnly,
					nan, nan, nan, nan, nan, nan,
				];
			}

			var count = past.Count;
			// i 番目の走（count は今回）の、前走からの日数
			int Gap(int i) => ((i < count ? past[i].Race.Date : date) - past[i - 1].Race.Date).Days;

			var meet = new int[opponents.Count];
			var beat = new int[opponents.Count];
			var lost = new int[opponents.Count];
			foreach (var x in past)
			{
				foreach (var other in x.Race.Runs)
				{
					if (ReferenceEquals(other, x) || !opponents.TryGetValue(other.Horse, out var i)) continue;
					meet[i]++;
					if (x.Finish < other.Finish) beat[i]++;
					if (other.Finish < x.Finish) lost[i]++;
				}
			}

			var last5 = past.Skip(count - 5).ToArray();
			var peak = Max(past.Select(x => x.TimeIndex));
			var lastTop3 = past.FindLastIndex(x => x.Finish <= 3);
			var lastWin = past.FindLastIndex(x => x.Finish == 1);
			var same = past.Where(x => x.Race.Jump == race.Jump && x.Race.Grass == race.Grass).ToArray();
			var layoff = Enumerable.Range(1, count).LastOrDefault(i => LayoffDays <= Gap(i));
			var fresh = Enumerable.Range(1, count - 1).Where(i => LayoffDays <= Gap(i)).ToArray();
			var before = _jockeys[past[^1].Jockey];
			var last = past[^1];
			var nexts = last.Race.Runs.Where(x => !ReferenceEquals(x, last))
				.Select(x => (x.Finish, Next: GetNext(x)))
				.Where(x => x.Next != null)
				.ToArray();
			var beatenBy = nexts.Where(x => x.Finish < last.Finish).Select(x => x.Next!).ToArray();
			var rivals = nexts.Select(x => x.Next!).ToArray();

			return
			[
				jockey.Count, jockey.Since(date.AddDays(-365)).Count,
				meet.Count(x => 0 < x), meet.Where((x, i) => 0 < x && lost[i] == x).Count(), Divide(beat.Sum(), meet.Sum()),
				past.Count(x => date.AddDays(-60) <= x.Race.Date), past.Count(x => date.AddDays(-90) <= x.Race.Date),
				Enumerable.Range(1, count).Skip(count - 5).Count(i => Gap(i) <= ShortGapDays),
				peak - Mean(past.Skip(count - 3).Select(x => x.TimeIndex)), count - 1 - lastTop3, (date - past[Math.Max(lastTop3, 0)].Race.Date).Days,
				ageRank,
				count - 1 - lastWin, Divide(past.Count(x => x.Finish <= 3), count),
				same.Length, same.Count(x => Math.Abs(x.Race.Distance - race.Distance) <= NearDistance),
				GetJockeyRate(jockey) - GetJockeyRate(before),
				trainer30.Count, trainer30.Rate,
				surface, count - layoff + 1, fresh.Length, Divide(fresh.Count(i => past[i].Finish <= 3), fresh.Length),
				Mean(last5.Where(x => !x.Trouble).Select(x => x.Finish / x.Race.Heads)), last5.Count(x => x.Trouble),
				date.Month, mareOnly,
				GetPosition(beatenBy), Divide(beatenBy.Count(x => x.Finish <= 3), beatenBy.Length), beatenBy.Length,
				GetPosition(rivals), Divide(rivals.Count(x => x.Finish <= 3), rivals.Length), rivals.Length,
			];
		}

		/// <summary>run の馬の、run のすぐ次の走。まだ見えていなければ null</summary>
		private ValueRun? GetNext(ValueRun run)
		{
			var runs = _horses[run.Horse];
			return runs.ElementAtOrDefault(runs.IndexOf(run) + 1);
		}

		private static double GetPosition(ValueRun[] runs) => Mean(runs.Select(x => Divide(x.Finish - 1, x.Race.Runs.Length - 1)));

		private static double GetJockeyRate(Rides x) => MinJockeyRides <= x.Count ? x.Since(DateTime.MinValue).Rate : double.NaN;

		private double[]?[] CreateEdges(ValueRun[] targets)
		{
			var early = targets.Where(x => EdgeStart <= x.Race.Date && x.Race.Date < EdgeEnd).ToArray();
			return ConditionIndexes.Select(c =>
			{
				var values = early.Select(x => GetRaw(x, c)).Where(x => !double.IsNaN(x)).ToArray();
				if (values.Distinct().Count() <= 10) return null;
				Array.Sort(values);
				return new[] { 0.2, 0.4, 0.6, 0.8 }.Select(q => SortedArrayStatistics.QuantileCustom(values, q, QuantileDefinition.R7)).Distinct().ToArray();
			}).ToArray();
		}

		private static double GetRaw(ValueRun run, int column)
		{
			var features = run.Features.NotNull();
			return column < features.Length ? features[column] : run.Added[column - features.Length];
		}

		private void SetBins(ValueRun run)
		{
			run.Conditions = ConditionIndexes.Select((c, i) =>
			{
				var value = GetRaw(run, c);
				return Edges[i] is { } edges && !double.IsNaN(value) ? edges.Count(x => x < value) : value;
			}).ToArray();
			run.Keys = new Keys(run);
		}

		private static void SetExpected(ValueRace race)
		{
			if (race.Targets.Length < 5 || race.Targets.Any(x => double.IsNaN(x.Odds))) return;

			var market = GetMarket(race.Targets.Select(x => x.Odds), FinalPower);
			var (p2, p3) = RacePredictionExtension.Harville(market);
			race.Targets.ForEach((x, i) =>
			{
				x.Expected = market[i];
				x.ExpectedTop3 = market[i] + p2[i] + p3[i];
			});
		}

		/// <summary>回帰で見込みを出す種類（着順〜前半位置）の、各走の実際の値</summary>
		private Dictionary<ValueRun, double[]> GetActuals()
		{
			var results = new Dictionary<ValueRun, double[]>();
			var bases = new Dictionary<(string, bool, int, string), (double Sum, int Count)>();
			foreach (var day in _races.Where(x => 0 < x.Targets.Length).GroupBy(x => x.Date))
			{
				var times = new List<((string, bool, int, string) Key, double Time)>();
				foreach (var race in day)
				{
					var n = race.Targets.Length;
					var key = (race.Place, race.Grass, race.Distance, race.Condition);
					var time = race.Targets.Where(x => x.Finish == 1).Select(x => x.Time).DefaultIfEmpty(double.NaN).Min();
					var standard = bases.TryGetValue(key, out var b) ? b.Sum / b.Count : double.NaN;
					var agaris = race.Targets.Select(x => x.Agari).Where(x => 0 < x).ToArray();
					var agari = agaris.Length == 0 ? double.NaN : ArrayStatistics.MedianInplace(agaris);
					foreach (var x in race.Targets)
					{
						results[x] = double.IsNaN(x.Expected)
							? Enumerable.Repeat(double.NaN, Kinds.Length - DirectKinds).ToArray()
							: [(x.Finish - 1) / (n - 1), x.Time - time, x.Time - standard, 0 < x.Agari ? x.Agari - agari : double.NaN, x.FirstCorner / n];
					}
					if (!double.IsNaN(time)) times.Add((key, time));
				}
				// 同じ日のレースを基準に入れない
				foreach (var (key, time) in times)
				{
					var b = bases.GetValueOrDefault(key);
					bases[key] = (b.Sum + time, b.Count + 1);
				}
			}
			return results;
		}

		private static float[] CreateRegressionMatrix(IEnumerable<ValueRun> runs) => runs
			.SelectMany(x => new[] { (float)Math.Log(x.Expected), x.Race.Targets.Length, x.Race.Grass ? 1f : 0f, x.Race.Distance })
			.ToArray();

		private static Dictionary<int, string[]> CreateRegressions(ValueRun[] targets, Dictionary<ValueRun, double[]> actuals)
		{
			var years = targets.Select(x => x.Race.Date.Year).Distinct().OrderBy(x => x).Skip(1).ToArray();
			var results = years.ToDictionary(x => x, x => new string[Kinds.Length - DirectKinds]);
			foreach (var kind in Enumerable.Range(0, Kinds.Length - DirectKinds))
			{
				var rows = targets.Where(x => !double.IsNaN(actuals[x][kind])).ToArray();
				var matrix = CreateRegressionMatrix(rows);
				var labels = rows.Select(x => (float)actuals[x][kind]).ToArray();
				foreach (var year in years)
				{
					var count = rows.Count(x => x.Race.Date.Year < year);
					using var model = LightGbmModel.Train(RegressionParameters, RegressionIterations, new(matrix.AsSpan(0, count * RegressionColumns), labels.AsSpan(0, count))).Model;
					results[year][kind] = model.Text;
				}
			}
			return results;
		}

		private void SetResiduals(ValueRun[] targets, Dictionary<ValueRun, double[]> actuals)
		{
			foreach (var x in targets)
			{
				x.Residuals = new double[Kinds.Length];
				Array.Fill(x.Residuals, double.NaN);
				x.Residuals[0] = (x.Finish == 1 ? 1 : 0) - x.Expected;
				x.Residuals[1] = (x.Finish <= 3 ? 1 : 0) - x.ExpectedTop3;
			}

			foreach (var group in targets.GroupBy(x => x.Race.Date.Year))
			{
				var year = Regressions.Keys.Where(x => x <= group.Key).DefaultIfEmpty().Max();
				if (year == 0) continue;

				var rows = group.ToArray();
				var matrix = CreateRegressionMatrix(rows);
				for (var kind = 0; kind < Kinds.Length - DirectKinds; kind++)
				{
					using var model = new LightGbmModel(Regressions[year][kind]);
					var expected = model.Predict(matrix, RegressionColumns);
					for (var i = 0; i < rows.Length; i++) rows[i].Residuals[DirectKinds + kind] = actuals[rows[i]][kind] - expected[i];
				}
			}
		}

		private void AdvanceResiduals(DateTime date)
		{
			for (; _nextResidual < _races.Length && IsPast(_races[_nextResidual], date); _nextResidual++)
			{
				var targets = _races[_nextResidual].Targets;
				foreach (var (run, popularity) in targets.Zip(GetPopularity(targets.Select(x => x.Expected))))
				{
					GetOrAdd(_horseResiduals, run.Horse).Add(run, popularity);

					var has = !double.IsNaN(run.Expected);
					var win = has && run.Finish == 1 ? 1 : 0;
					var expected = has ? run.Expected : 0;
					for (var e = 0; e < Entities.Length; e++)
					{
						var key = Entities[e].Key(run, run.Keys);
						if (!_entities[e].TryGetValue(key, out var sums)) _entities[e][key] = sums = new double[4 + (EntityKinds - DirectKinds) * 2];
						sums[0] += win;
						sums[1] += expected;
						sums[2] += has && run.Finish <= 3 ? 1 : 0;
						sums[3] += has ? run.ExpectedTop3 : 0;
						for (var k = DirectKinds; k < EntityKinds; k++)
						{
							if (double.IsNaN(run.Residuals[k])) continue;
							sums[2 + k] += run.Residuals[k];
							sums[2 + k + EntityKinds - DirectKinds]++;
						}
					}
					for (var c = 0; c < _conditions.Length; c++)
					{
						if (OikiriConditions[c] && run.Race.Date < EdgeStart) continue;
						var sums = _conditions[c].GetValueOrDefault(run.Conditions[c]);
						_conditions[c][run.Conditions[c]] = (sums.Win + win, sums.Expected + expected);
					}
				}
			}
		}

		/// <summary>race.Targets の全列の値</summary>
		private float[][] GetValues(ValueRace race)
		{
			// 列ごとの、race.Targets の順の順位
			static double[][] GetRanks(double[][] rows) => Enumerable.Range(0, rows.FirstOrDefault()?.Length ?? 0)
				.Select(c => rows.Select(x => x[c]).ToArray())
				.Select(column => column.Select(x => GetPercentile(x, column)).ToArray())
				.ToArray();

			var pasts = race.Targets.Select(x => _horseResiduals.GetValueOrDefault(x.Horse) ?? new HorseResiduals()).ToArray();
			var horses = race.Targets.Select((x, i) => pasts[i].GetValues(x)).ToArray();
			var ranks = GetRanks(horses);
			var changes = GetPopularity(race.Targets.Select(x => x.Market)).Select((x, i) => pasts[i].GetChanges(x)).ToArray();
			var changeRanks = GetRanks(changes);
			var markets = ValueMarket.GetValues(race);

			return race.Targets.Select((run, i) =>
			{
				var values = new List<float>(Columns.Length);
				values.AddRange(run.Features.NotNull());
				values.AddRange(run.Added);
				for (var c = 0; c < ranks.Length; c++)
				{
					values.Add((float)horses[i][c]);
					values.Add((float)ranks[c][i]);
				}
				for (var e = 0; e < Entities.Length; e++)
				{
					var sums = _entities[e].GetValueOrDefault(Entities[e].Key(run, run.Keys)) ?? new double[4 + (EntityKinds - DirectKinds) * 2];
					values.Add((float)Math.Log((sums[0] + 20) / (sums[1] + 20)));
					values.Add((float)Math.Log((sums[2] + 60) / (sums[3] + 60)));
					for (var k = DirectKinds; k < EntityKinds; k++) values.Add((float)(sums[2 + k] / (sums[2 + k + EntityKinds - DirectKinds] + 20)));
				}
				for (var c = 0; c < _conditions.Length; c++)
				{
					var sums = _conditions[c].GetValueOrDefault(run.Conditions[c]);
					values.Add((float)Math.Log((sums.Win + 20) / (sums.Expected + 20)));
				}
				values.AddRange(changes[i].Select(x => (float)x));
				values.AddRange(changeRanks.Select(x => (float)x[i]));
				values.AddRange(markets[i].Select(x => (float)x));
				return values.ToArray();
			}).ToArray();
		}

		private static double Divide(double a, double b) => b == 0 ? double.NaN : a / b;

		private static double Mean(IEnumerable<double> values) => values.Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average();

		private static double Max(IEnumerable<double> values) => values.Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Max();

		/// <summary>48 列の順位: (小さい数 + 同値数 / 2) ÷ 有効数。有効値 2 未満は欠損（SingleExtension.GetRank と違い、同値は完全一致だけ）</summary>
		private static double GetRank(double value, double[] values)
		{
			var valid = values.Count(x => !double.IsNaN(x));
			return double.IsNaN(value) || valid < 2 ? double.NaN : (values.Count(x => x < value) + values.Count(x => x == value) / 2d) / valid;
		}

		/// <summary>期待との差の順位: 同値を平均順位にした順位 ÷ 有効数。有効値 1 でも値を出す</summary>
		internal static double GetPercentile(double value, double[] values) => double.IsNaN(value)
			? double.NaN
			: (values.Count(x => x < value) + (values.Count(x => x == value) + 1) / 2d) / values.Count(x => !double.IsNaN(x));

		private static T GetOrAdd<T>(Dictionary<string, T> dic, string key) where T : new()
		{
			if (!dic.TryGetValue(key, out var value)) dic[key] = value = new T();
			return value;
		}

		/// <summary>人・血統・コースの集計キーに使う区分</summary>
		internal readonly struct Keys
		{
			public Keys(ValueRun run)
			{
				var features = run.Features.NotNull();
				var gate = run.Umaban / (double)run.Race.Targets.Length;
				Surface = run.Race.Grass ? 1 : 0;
				Layoff = LayoffDays <= features[RestDaysIndex] ? 1 : 0;
				Debut = float.IsNaN(features[RaceCountIndex]) || features[RaceCountIndex] == 0 ? 1 : 0;
				Distance = GetIndex(run.Race.Distance, 1300, 1700, 2100, 9999);
				Gate = GetIndex(gate, 0.25, 0.5, 0.75, 1.01);
				Gender = (int)(features[GenderIndex] * 2);
			}

			public int Surface { get; }
			public int Layoff { get; }
			public int Debut { get; }
			public int Distance { get; }
			public int Gate { get; }
			public int Gender { get; }

			private static int GetIndex(double value, params double[] uppers) => uppers.Count(x => x < value);
		}

		/// <summary>騎手・調教師の騎乗を日付順に持つ</summary>
		private class Rides
		{
			private readonly List<DateTime> _dates = [];
			// i 番目までの騎乗の 3 着内の数
			private readonly List<int> _top3 = [0];

			public int Count => _dates.Count;

			public void Add(ValueRun run)
			{
				_dates.Add(run.Race.Date);
				_top3.Add(_top3[^1] + (run.Finish <= 3 ? 1 : 0));
			}

			/// <summary>date 以降の騎乗数と 3 着内率</summary>
			public (int Count, double Rate) Since(DateTime date)
			{
				var (lo, hi) = (0, _dates.Count);
				while (lo < hi)
				{
					var mid = (lo + hi) / 2;
					if (_dates[mid] < date) lo = mid + 1;
					else hi = mid;
				}
				var count = _dates.Count - lo;
				return (count, Divide(_top3[^1] - _top3[lo], count));
			}
		}

		/// <summary>1 頭の過去の走の期待との差と売れ方</summary>
		private class HorseResiduals
		{
			private readonly List<double[]> _runs = [];
			private readonly List<Keys> _keys = [];
			private readonly List<double> _popularities = [];

			public void Add(ValueRun run, double popularity)
			{
				_runs.Add(run.Residuals);
				_keys.Add(run.Keys);
				_popularities.Add(popularity);
			}

			/// <summary>今回の売れ方と、前走・近 5 走の平均との差</summary>
			public double[] GetChanges(double popularity) =>
			[
				popularity - _popularities.LastOrDefault(double.NaN),
				popularity - Mean(_popularities.Skip(_popularities.Count - 5)),
			];

			/// <summary>種類 × 集計の順の値</summary>
			public double[] GetValues(ValueRun run)
			{
				var results = new double[Kinds.Length * HorseAggregates.Length];
				for (var k = 0; k < Kinds.Length; k++)
				{
					double Average(int from, Func<Keys, bool> where)
					{
						var (sum, count) = (0d, 0);
						for (var i = from; i < _runs.Count; i++)
						{
							if (!where(_keys[i]) || double.IsNaN(_runs[i][k])) continue;
							sum += _runs[i][k];
							count++;
						}
						return sum / (count + 2);
					}

					var at = k * HorseAggregates.Length;
					results[at] = _runs.Count == 0 ? double.NaN : _runs[^1][k];
					results[at + 1] = Average(Math.Max(_runs.Count - 5, 0), _ => true);
					results[at + 2] = Average(0, _ => true);
					results[at + 3] = Average(0, x => x.Surface == run.Keys.Surface);
					results[at + 4] = Average(0, x => x.Distance == run.Keys.Distance);
				}
				return results;
			}
		}
	}
}
