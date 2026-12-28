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
			var race = CreateRace("r4", "2020/06/20", "", "h1", "new", "n3", "n4", "n5");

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
			var races = CreateRaces();
			var trained = new ValueHistory(races, 0).CreateMatrix(races[3].Targets);

			var predicted = new ValueHistory(CreateRaces().Take(3), 0).GetFeatures(CreateRaces()[3]);

			Assert.That(predicted.SelectMany(x => x), Is.EqualTo(trained));
		}

		[Test]
		public void TrainingUsesOnlyRacesWithOddsForAllHorses()
		{
			var races = CreateRaces();
			var odds = races.SelectMany(x => x.Targets).ToDictionary(x => (x.Race.RaceId, x.Umaban), _ => 5.0);
			odds.Remove(("r2", 3));
			odds[("r2b", 3)] = 0;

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
			var odds = races.SelectMany(x => x.Targets).ToDictionary(x => (x.Race.RaceId, x.Umaban), _ => 5.0);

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

		private static ValueRace Race(string raceid, string date, params string[] horses) => CreateRace(raceid, date, "O-", horses);

		/// <param name="owner">馬主 ID の接頭辞。空なら馬主なし（出馬表）</param>
		/// <param name="horses">着順に並べた馬 ID</param>
		private static ValueRace CreateRace(string raceid, string date, string owner, params string[] horses) => new(raceid, DateTime.Parse(date), "東京", true, "良", 1600, horses.Length, false,
			horses.Select((x, i) => new ValueRun
			{
				Horse = x,
				Jockey = x is "h1" or "x5" ? "J" : $"J-{x}",
				Trainer = "T",
				Owner = owner.Length == 0 ? "" : owner + x,
				UmaOwner = "U-" + x,
				Umaban = i + 1,
				Finish = i + 1,
				Odds = 5,
				Time = 95 + i,
				Agari = 34 + i,
				FirstCorner = i + 1,
				Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length],
			}).ToArray());
	}
}
