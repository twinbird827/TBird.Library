using System;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;
using TBird.Core;

namespace Netkeiba.Core.Tests
{
	public class ValueHistoryTests
	{
		// 5 頭とも単勝 5.0 なので、見込みの勝率は全頭 0.2
		private static ValueRace[] CreateRaces() =>
		[
			Race("r1", "2020/06/01", "h1", "h2", "h3", "h4", "h5"),
			Race("r2", "2020/06/10", "h2", "h1", "h3", "h4", "h5"),
			// 同じ日の別レース。5 着の x5 に h1 の騎手が乗る
			Race("r2b", "2020/06/10", "x1", "x2", "x3", "x4", "x5"),
			Race("r3", "2020/06/12", "h1", "n2", "n3", "n4", "n5"),
		];

		// 同じ日の別レースと、空ける日数の内側の走は過去の走に入れない
		[TestCase("r2", 0, 1f)]
		[TestCase("r3", 0, 3f)]
		[TestCase("r3", 3, 1f)]
		public void OnlyRunsBeforeGapAreCounted(string raceid, int gap, float rides)
		{
			Assert.That(Get(raceid, gap, "h1", "JockeyRides"), Is.EqualTo(rides));
		}

		[Test]
		public void ResidualsAreShrunk()
		{
			// h1 は 1 着と 2 着で、差は 0.8 と −0.2
			Assert.That(Get("r3", 0, "h1", "差_馬_1着_全走"), Is.EqualTo((0.8 - 0.2) / (2 + 2)).Within(1e-6));
			// 騎手は 3 回乗って 1 勝、見込みは 0.6 勝
			Assert.That(Get("r3", 0, "h1", "差_騎手_1着"), Is.EqualTo(Math.Log((1 + 20) / (0.6 + 20))).Within(1e-6));
		}

		// 対象は生産者 B・調教師 T・1600m。片方だけが同じ走（h2・h3・h6）の混ざり方で値が変わる
		[Test]
		public void BreederPairsCountOnlyRunsMatchingBothKeys()
		{
			ValueRace Create(string raceid, string date, int distance, params (string Horse, string Breeder, string Trainer)[] runs) => new(raceid, DateTime.Parse(date), "東京", true, "良", distance, runs.Length, false,
				runs.Select((x, i) => new ValueRun { Horse = x.Horse, Breeder = x.Breeder, Trainer = x.Trainer, Umaban = i + 1, Finish = i + 1, Odds = 5, Time = 95 + i, Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length] }).ToArray());
			var target = Create("t", "2020/06/20", 1600, ("h9", "B", "T"), ("o1", "O", "O"), ("o2", "O", "O"), ("o3", "O", "O"), ("o4", "O", "O"));
			ValueRace[] races =
			[
				Create("a1", "2020/06/01", 1600, ("h1", "B", "T"), ("h2", "B", "O"), ("h3", "O", "T"), ("h4", "O", "O"), ("h5", "O", "O")),
				Create("a2", "2020/06/10", 1200, ("h6", "B", "T"), ("h7", "O", "O"), ("h8", "O", "O"), ("x1", "O", "O"), ("x2", "O", "O")),
				target,
			];

			var values = new ValueHistory(races, 0).CreateMatrix([target.Targets[0]]);

			// 調教師は h1・h6 の 2 走 2 勝、距離は h1・h2 の 2 走 1 勝。見込みはどちらも 0.4 勝
			Assert.That(values[Array.IndexOf(ValueHistory.Columns, "差_生産者×調教師_1着")], Is.EqualTo(Math.Log((2 + 20) / (0.4 + 20))).Within(1e-6));
			Assert.That(values[Array.IndexOf(ValueHistory.Columns, "差_生産者×距離_1着")], Is.EqualTo(Math.Log((1 + 20) / (0.4 + 20))).Within(1e-6));
		}

		// 5 月の h1 の勝ちは、6 月の集計に入らない
		[Test]
		public void SeasonIsCountedByMonthAndGender()
		{
			float[] genders = [0, 1, 1, 1, 0.5f];
			double[] GetValues(Func<int, float> gender, string column)
			{
				var target = SetFeature(Race("t", "2020/06/20", "h1", "n2", "n3", "n4", "n5"), "Gender", gender);
				ValueRace[] races =
				[
					SetFeature(Race("a1", "2020/05/20", "h1", "x2", "x3", "x4", "x5"), "Gender", i => genders[i]),
					SetFeature(Race("a2", "2020/06/01", "h1", "y2", "y3", "y4", "y5"), "Gender", i => genders[i]),
					target,
				];
				return GetRows(races, 0, target.Targets, column, 1).Select(x => x[0]).ToArray();
			}

			var (mare, male, gelding) = (Math.Log(21 / 20.2), Math.Log(20 / 20.6), Math.Log(20 / 20.2));
			Assert.That(GetValues(i => genders[i], "差_月×性_1着"), Is.EqualTo(new[] { mare, male, male, male, gelding }).Within(1e-6));
			// h1 以外は初出走
			Assert.That(GetValues(i => genders[i], "Month"), Is.All.EqualTo(6));
			Assert.That(GetValues(i => genders[i], "MareOnly"), Is.All.EqualTo(0));
			Assert.That(GetValues(_ => 0, "MareOnly"), Is.All.EqualTo(1));
		}

		// h1 に先着したのは k1 だけ。k1 の次の次の走（6/12）は数えない
		[TestCase(3, new[] { 0.25, 1, 1, 0.125, 1, 2 })]
		[TestCase(0, new[] { 0.25, 1, 1, 1.25 / 3, 2d / 3, 3 })]
		[TestCase(10, new[] { double.NaN, double.NaN, 0, double.NaN, double.NaN, 0 })]
		public void RivalNextUsesOnlyVisibleNextRun(int gap, double[] expected)
		{
			var target = Race("t", "2020/06/20", "h1", "new", "n3", "n4", "n5");
			ValueRace[] races =
			[
				Race("a1", "2020/06/01", "k1", "h1", "k3", "k4", "k5"),
				Race("a2", "2020/06/10", "k3", "k1", "x3", "x4", "x5"),
				Race("a3", "2020/06/12", "y1", "y2", "y3", "y4", "k1"),
				Race("a4", "2020/06/17", "z1", "z2", "z3", "z4", "k4"),
				target,
			];

			var rows = GetRows(races, gap, target.Targets[..2], "BeatenByNextPos", 6);

			Assert.That(rows[0], Is.EqualTo(expected).Within(1e-6));
			Assert.That(rows[1], Is.All.NaN);
		}

		// 48 列の順位は (小さい数 + 同値数 / 2) ÷ 有効数、期待との差の順位は平均順位 ÷ 有効数
		[Test]
		public void TwoKindsOfRankTreatTiesDifferently()
		{
			Assert.That(new[] { "h1", "h2" }.Select(x => Get("r2", 0, x, "RunsSinceWinRank")), Is.EqualTo(new[] { 0.1f, 0.6f }).Within(1e-6f));
			Assert.That(new[] { "h1", "h2" }.Select(x => Get("r2", 0, x, "差_馬_1着_全走_順位")), Is.EqualTo(new[] { 1f, 0.5f }).Within(1e-6f));
		}

		// r3 で過去の走があるのは h1 だけ
		[Test]
		public void SingleValidValueIsRankedOnlyInResiduals()
		{
			Assert.That(Get("r3", 0, "h1", "RunsSinceWinRank"), Is.NaN);
			Assert.That(Get("r3", 0, "h1", "差_馬_1着_直近_順位"), Is.EqualTo(1f));
		}

		[Test]
		public void MissingOwnerIsFilledFromLastRunThenUma()
		{
			var history = new ValueHistory(CreateRaces(), 0);
			var race = CreateRace("r4", "2020/06/20", "", _ => 5, "h1", "new", "n3", "n4", "n5");

			var rows = history.GetFeatures(race);

			Assert.That(race.Targets.Single(x => x.Horse == "h1").Owner, Is.EqualTo("O-h1"));
			Assert.That(race.Targets.Single(x => x.Horse == "new").Owner, Is.EqualTo("U-new"));
			// h1 は 3 走 2 勝、見込みは 0.6 勝
			var row = rows[Array.FindIndex(race.Targets, x => x.Horse == "h1")];
			Assert.That(row[Array.IndexOf(ValueHistory.Columns, "差_馬主_1着")], Is.EqualTo(Math.Log((2 + 20) / (0.6 + 20))).Within(1e-6));
		}

		[Test]
		public void PredictionRejectsHistoryWithLaterResults()
		{
			var history = new ValueHistory(CreateRaces(), 0);

			Assert.That(() => history.GetFeatures(Race("r0", "2020/06/12", "h1", "h2")), Throws.InvalidOperationException);
		}

		[Test]
		public void PredictionUsesSameValuesAsTraining()
		{
			// 学習側の対象レースの単勝は確定オッズなので、発走前オッズと違う値にする
			ValueRace Target(Func<int, double> odds) => CreateRace("r3", "2020/06/12", "O-", odds, "h1", "n2", "n3", "n4", "n5");
			ValueRace[] races = [.. CreateRaces().Take(3), Target(i => 10 - i)];
			var odds = CreateOdds(2, 3, 4, 5, 6);
			odds[(RaceOdds.Now, 2)] = Enumerable.Range(1, 5).ToDictionary(x => x, x => (x + 0.1, x + 0.5));
			odds[(RaceOdds.Now, 4)] = Enumerable.Range(2, 4).ToDictionary(x => 100 + x, x => (x * 3.5, double.NaN));
			foreach (var minutes in ValueMarket.Points)
			{
				odds[(minutes, 1)] = Enumerable.Range(1, 5).ToDictionary(x => x, x => (minutes - x * 2.0, double.NaN));
				odds[(minutes, 2)] = Enumerable.Range(1, 5).ToDictionary(x => x, x => (minutes / 10.0 + x, minutes / 5.0 + x));
			}
			var trained = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, new() { ["r3"] = odds }).Matrix;

			var target = Target(i => 2 + i);
			target.Odds = odds;
			var predicted = new ValueHistory(CreateRaces().Take(3), 0).GetFeatures(target);

			Assert.That(predicted.SelectMany(x => x), Is.EqualTo(trained));
			foreach (var column in ValueMarket.Columns.Append("急変_前走"))
			{
				Assert.That(predicted.Select(x => x[Array.IndexOf(ValueHistory.Columns, column)]), Has.Some.Not.NaN, column);
			}
		}

		[Test]
		public void PopularityChangesMatchHandCalculation()
		{
			Assert.That(ValueHistory.Columns[^25..^21], Is.EqualTo(new[] { "急変_前走", "急変_近5走", "急変_前走_順位", "急変_近5走_順位" }));

			double Odds(int day, int i) => day == 5 && i == 4 ? double.NaN : day + 1.2 + i * 1.5;
			var races = Enumerable.Range(1, 7)
				.Select(d => CreateRace($"a{d}", $"2020/06/0{d}", "O-", i => Odds(d, i), "h1", d is 3 or 5 ? "h2" : $"x{d}", $"y{d}", $"z{d}", $"w{d}"))
				.Append(Race("t", "2020/06/20", "h1", "h2", "new", "n4", "n5"))
				.ToArray();
			double[] odds = [2, 4, 8, 16, 32];
			double Past(int day, int i) => GetPopularity(1.0101548, Enumerable.Range(0, 5).Select(x => Odds(day, x)).ToArray(), i);
			var (h1, h2) = (GetPopularity(1.0544380, odds, 0), GetPopularity(1.0544380, odds, 1));

			var h1Last5 = h1 - (Past(3, 0) + Past(4, 0) + Past(6, 0) + Past(7, 0)) / 4;
			var h2Last5 = h2 - Past(3, 1);
			Assert.That(h1Last5, Is.GreaterThan(h2Last5));
			Assert.That(GetChanges(races, 0, odds, "h1"), Is.EqualTo(new[] { h1 - Past(7, 0), h1Last5, 1, 1 }).Within(1e-6));
			Assert.That(GetChanges(races, 0, odds, "h2"), Is.EqualTo(new[] { double.NaN, h2Last5, double.NaN, 0.5 }).Within(1e-6));
			Assert.That(GetChanges(races, 0, odds, "new"), Is.All.NaN);
		}

		// 6/17 の走は、対象の 3 日前なので入らない
		[Test]
		public void PopularityChangesIgnoreRunsInsideGap()
		{
			ValueRace[] races =
			[
				CreateRace("a1", "2020/06/16", "O-", i => 3 + i, "h1", "x2", "x3", "x4", "x5"),
				CreateRace("a2", "2020/06/17", "O-", i => 9 - i, "h1", "y2", "y3", "y4", "y5"),
				Race("t", "2020/06/20", "h1", "n2", "n3", "n4", "n5"),
			];
			double[] odds = [2, 4, 8, 16, 32];

			var expected = GetPopularity(1.0544380, odds, 0) - GetPopularity(1.0101548, [3, 4, 5, 6, 7], 0);

			Assert.That(GetChanges(races, 3, odds, "h1"), Is.EqualTo(new[] { expected, expected, 1, 1 }).Within(1e-6));
		}

		[Test]
		public void TrainingUsesOnlyRacesWithOddsForAllHorses()
		{
			var races = CreateRaces();
			var odds = races.ToDictionary(x => x.RaceId, _ => CreateOdds(5, 5, 5, 5, 5));
			odds["r2"][(RaceOdds.Now, 1)].Remove(3);
			odds["r2b"] = CreateOdds(5, 5, double.NaN, 5, 5);

			var data = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, odds);

			Assert.That(data.Rows, Is.EqualTo(races[0].Targets.Concat(races[3].Targets)));
		}

		[Test]
		public void EdgesIgnoreRunsBefore2010()
		{
			// 区切りは 10 種類を超える値が無いと作られない
			ValueRace[] Create() => Enumerable.Range(1, 3)
				.Select(d => SetFeature(Race($"r{d}", $"2010/06/0{d}", "h1", "h2", "h3", "h4", "h5"), "Weight", i => d * 10 + i))
				.ToArray();
			var old = CreateRaces2009().Select(x => SetFeature(x, "Weight", i => 1000 + i));

			var edges = new ValueHistory(old.Concat(Create()), 0).Edges;

			Assert.That(edges, Has.Some.Not.Null);
			Assert.That(edges, Is.EqualTo(new ValueHistory(Create(), 0).Edges));
		}

		// 2010 年より前の追切は空の行なので、追切の条件の列だけ集計に入れない
		[TestCase("差_条件_OikiriRating", 0, 0)]
		[TestCase("差_条件_Gender", 2, 0.4)]
		public void OikiriConditionsIgnoreRunsBefore2010(string column, double win, double expected)
		{
			var target = Race("r1", "2010/06/01", "h1", "h2", "h3", "h4", "h5");
			var races = CreateRaces2009().Append(target).ToArray();
			foreach (var name in new[] { "OikiriRating", "Gender" }) races.ForEach(x => SetFeature(x, name, i => i == 0 ? 1 : 0));

			var values = new ValueHistory(races, 0).CreateMatrix([target.Targets[0]]);

			Assert.That(values[Array.IndexOf(ValueHistory.Columns, column)], Is.EqualTo(Math.Log((win + 20) / (expected + 20))).Within(1e-6));
		}

		[Test]
		public void TrainingStartsAt2010()
		{
			var first = Race("r1", "2010/01/01", "h1", "h2", "h3", "h4", "h5");
			var races = CreateRaces2009().Append(first).ToArray();
			var odds = races.ToDictionary(x => x.RaceId, _ => CreateOdds(5, 5, 5, 5, 5));

			var data = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, odds);

			Assert.That(data.Rows, Is.EqualTo(first.Targets));
		}

		// 1 日分だけだと基準タイムが無く、2010 年用の回帰の学習行が 0 行になる
		private static ValueRace[] CreateRaces2009() =>
		[
			Race("p1", "2009/12/30", "h1", "h2", "h3", "h4", "h5"),
			Race("p2", "2009/12/31", "h1", "h2", "h3", "h4", "h5"),
		];

		/// <param name="value">race.Targets の位置ごとの値</param>
		private static ValueRace SetFeature(ValueRace race, string name, Func<int, float> value)
		{
			var column = Array.IndexOf(OptimizedHorseFeatures.GetFeaturesNames(), name);
			race.Targets.ForEach((x, i) => x.Features![column] = value(i));
			return race;
		}

		private static float Get(string raceid, int gap, string horse, string column)
		{
			var races = CreateRaces();
			var run = races.Single(x => x.RaceId == raceid).Targets.Single(x => x.Horse == horse);
			return new ValueHistory(races, gap).CreateMatrix([run])[Array.IndexOf(ValueHistory.Columns, column)];
		}

		/// <summary>runs の順の、column から count 列の値</summary>
		private static double[][] GetRows(ValueRace[] races, int gap, ValueRun[] runs, string column, int count)
		{
			var matrix = new ValueHistory(races, gap).CreateMatrix(runs);
			var start = Array.IndexOf(ValueHistory.Columns, column);
			return runs.Select((_, i) => matrix.Skip(i * ValueHistory.Columns.Length + start).Take(count).Select(x => (double)x).ToArray()).ToArray();
		}

		/// <summary>最後のレースを、発走前オッズ odds（馬番順）で学習データにしたときの急変の 4 列</summary>
		private static double[] GetChanges(ValueRace[] races, int gap, double[] odds, string horse)
		{
			var data = STEP3Trainer.CreateData(new ValueHistory(races, gap), races, new() { [races[^1].RaceId] = CreateOdds(odds) });
			var start = Array.FindIndex(data.Rows, x => x.Horse == horse) * ValueHistory.Columns.Length + Array.IndexOf(ValueHistory.Columns, "急変_前走");
			return data.Matrix[start..(start + 4)].Select(x => (double)x).ToArray();
		}

		/// <param name="win">馬番順の単勝</param>
		private static RaceOdds CreateOdds(params double[] win) => new()
		{
			[(RaceOdds.Now, 1)] = win.Select((x, i) => (x, i)).ToDictionary(x => x.i + 1, x => (x.x, double.NaN)),
		};

		/// <summary>log(勝率) − レース内の平均。勝率の合計を 1 にする割り算は、平均を引くと消える</summary>
		private static double GetPopularity(double power, double[] odds, int i) => -power * (Math.Log(odds[i]) - odds.Average(Math.Log));

		private static ValueRace Race(string raceid, string date, params string[] horses) => CreateRace(raceid, date, "O-", _ => 5, horses);

		/// <param name="owner">馬主 ID の接頭辞。空なら馬主なし（出馬表）</param>
		/// <param name="odds">horses の位置ごとの単勝</param>
		/// <param name="horses">着順に並べた馬 ID</param>
		private static ValueRace CreateRace(string raceid, string date, string owner, Func<int, double> odds, params string[] horses) => new(raceid, DateTime.Parse(date), "東京", true, "良", 1600, horses.Length, false,
			horses.Select((x, i) => new ValueRun
			{
				Horse = x,
				Jockey = x is "h1" or "x5" ? "J" : $"J-{x}",
				Trainer = "T",
				Owner = owner.Length == 0 ? "" : owner + x,
				UmaOwner = "U-" + x,
				Umaban = i + 1,
				Finish = i + 1,
				Odds = odds(i),
				Time = 95 + i,
				Agari = 34 + i,
				FirstCorner = i + 1,
				Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length],
			}).ToArray());
	}
}
