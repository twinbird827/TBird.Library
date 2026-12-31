using System;
using System.Collections.Generic;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class RacePredictionTests
	{
		// 発走後に開いたレースの確定オッズを、予想時のオッズとして t_odds に残さない
		[TestCase("15:40", "2026/11/15 15:30", true)]
		[TestCase("15:40", "2026/11/15 15:40", false)]
		[TestCase("9:50", "2026/11/15 9:40", true)]
		[TestCase("15:40", "2026/11/17 10:00", false)]
		[TestCase("", "2026/11/15 15:30", false)]
		public void IsBeforeStartComparesWithStartTime(string start, string now, bool expected)
		{
			var row = new Dictionary<string, string> { ["開催日"] = "2026/11/15", ["発走"] = start };

			Assert.That(RacePrediction.IsBeforeStart(row, DateTime.Parse(now)), Is.EqualTo(expected));
		}

		// 取消の馬（単勝なし）は市場の勝率にも順位にも数えず、値を欠損にして一覧に残す
		[Test]
		public void ScratchedHorseIsLeftOutOfProbabilities()
		{
			var results = RacePrediction.CalculatePrediction(Race("2.0", "0", "4.0", "4.0"), new[] { 0d, 0d, 0.5 }, new double[3], 1.26, 0.95, 0.82).ToArray();
			var runners = results.Where(x => x.Detail.Umaban != 2).ToArray();
			var scratched = results.Single(x => x.Detail.Umaban == 2);

			Assert.That(results.Select(x => x.Detail.Umaban), Is.EqualTo(new[] { 1, 2, 3, 4 }));
			Assert.That(runners.Sum(x => x.Win.Score), Is.EqualTo(1f).Within(1e-5f));
			Assert.That(runners.Select(x => x.Win.Rank), Is.EqualTo(new[] { 1, 3, 2 }));
			// 変化が 0 なら、割安度は合計 1 に直した勝率と市場の勝率の比になる
			var market = ValueHistory.GetMarket(new[] { 2.0, 4.0, 4.0 });
			Assert.That(runners.Select(x => x.Value.Score), Is.EqualTo(runners.Select((x, i) => x.Win.Score / (float)market[i])).Within(1e-5f));
			Assert.That(runners[2].Value.Score, Is.GreaterThan(1f));
			Assert.That(runners[0].EV.Score, Is.EqualTo(runners[0].Win.Score * 2f).Within(1e-5f));
			Assert.That(new[] { scratched.Win.Score, scratched.Top2.Score, scratched.Top3.Score, scratched.EV.Score, scratched.Value.Score, scratched.PlaceBreakEven, scratched.OutRate }, Is.All.NaN);
			Assert.That(scratched.IsAvoid, Is.False);
			Assert.That(new[] { scratched.Win.Rank, scratched.Top2.Rank, scratched.Top3.Rank, scratched.EV.Rank }, Is.All.Zero);
		}

		[Test]
		public void RaceWithoutAnyOddsIsRejected()
		{
			Assert.That(() => RacePrediction.GetRunners(Race("0", "0")), Throws.InvalidOperationException.With.Message.Contains("発売前"));
		}

		// 割安度は 2 番が約 0.80、3 番が約 1.08、4 番が約 1.32。1 番は取消
		[TestCase("G1古", 1.05, new[] { 0, 0, 2, 1 }, "割安買い(1.05以上) 4番")]
		[TestCase("G1古", 1.2, new[] { 0, 0, 0, 1 }, "割安買い(1.2以上) 4番")]
		[TestCase("G1古", 3.0, new[] { 0, 0, 0, 0 }, "割安買い(3以上) 見送り")]
		[TestCase("G1障", 1.05, new[] { 0, 0, 0, 0 }, "割安買い 対象外（障害）")]
		[TestCase("未勝利障", 1.05, new[] { 0, 0, 0, 0 }, "割安買い 対象外（障害）")]
		public void OnlyTopValueHorseOverLineIsBought(string grade, double line, int[] ranks, string text)
		{
			var results = RacePrediction.CalculatePrediction(RaceOf(grade, "0", "2.0", "4.0", "4.0"), new[] { 0d, 0.3, 0.5 }, new double[3], line, 0.95, 0.82).ToArray();

			Assert.That(results.Count(x => 1.05f <= x.Value.Score), Is.EqualTo(2));
			Assert.That(results.Select(x => x.Value.Rank), Is.EqualTo(ranks));
			Assert.That(RacePrediction.GetValueBetText(results, line), Is.EqualTo(text));
		}

		// これから売れると予想した馬の割安度をほかの馬に比べて割り引き、勝率は変えない。全頭が同じだけ売れるなら割安度も変わらない
		[Test]
		public void DriftChangesValueRelativelyButNotWin()
		{
			RacePrediction[] Predict(params double[] drifts) => RacePrediction.CalculatePrediction(Race("2.0", "4.0", "4.0"), new[] { 0d, 0.3, 0.5 }, drifts, 1.25, 0.95, 0.82).ToArray();
			var (before, after) = (Predict(0, 0, 0), Predict(0, 0, 0.4));

			Assert.That(after[2].Value.Score / after[0].Value.Score, Is.EqualTo(before[2].Value.Score / before[0].Value.Score * MathF.Exp(-0.4f)).Within(1e-5f));
			Assert.That(Predict(0.4, 0.4, 0.4).Select(x => x.Value.Score), Is.EqualTo(before.Select(x => x.Value.Score)).Within(1e-5f));
			Assert.That(after.Select(x => x.Win.Score), Is.EqualTo(before.Select(x => x.Win.Score)));
			Assert.That(before.Select(x => x.Value.Rank), Is.EqualTo(new[] { 0, 0, 1 }));
			Assert.That(after.Select(x => x.Value.Rank), Is.All.Zero);
		}

		// 圏外率が 95% を超えるのは 8 番だけ、割安度が 0.82 を下回るのは出力が負の 3 番だけ
		[TestCase("G1古", 0.95, 0.82, new[] { 3, 8 })]
		[TestCase("G1古", 0.95, 0, new[] { 8 })]
		[TestCase("G1古", 1, 0.82, new[] { 3 })]
		[TestCase("G1古", 1, 0, new int[0])]
		[TestCase("G1障", 0.95, 0.82, new int[0])]
		public void HorseOverOutRateLineOrUnderOverpricedLineIsAvoided(string grade, double outRateLine, double overpricedLine, int[] umabans)
		{
			var results = RacePrediction.CalculatePrediction(RaceOf(grade, OddsWithLongShot), new[] { 0, 0, -1d, 0, 0, 0, 0, 0 }, new double[8], 1.26, outRateLine, overpricedLine).ToArray();

			Assert.That(results.Where(x => x.IsAvoid).Select(x => x.Detail.Umaban), Is.EqualTo(umabans));
			Assert.That(results.Select(x => x.OutRate), Is.All.InRange(0f, 1f));
			Assert.That(results[7].OutRate, Is.GreaterThan(0.95f));
		}

		// 8 番は EV も割安度も最大だが、圏外率が高くグレーになる
		[Test]
		public void AvoidedHorseIsLeftOutOfRanksButStillBought()
		{
			var results = RacePrediction.CalculatePrediction(Race(OddsWithLongShot), new[] { 0, 0, 0, 0, 0, 0, 0, 1d }, new double[8], 1.26, 0.95, 0.82).ToArray();
			var avoided = results[7];

			Assert.That(results.Where(x => x.IsAvoid), Is.EqualTo(new[] { avoided }));
			Assert.That(results.Max(x => x.EV.Score), Is.EqualTo(avoided.EV.Score));
			foreach (var score in new Func<RacePrediction, RaceScore>[] { x => x.Win, x => x.Top2, x => x.Top3, x => x.EV })
			{
				Assert.That(score(avoided).Rank, Is.Zero);
				Assert.That(results.Take(7).Select(x => score(x).Rank), Is.EquivalentTo(Enumerable.Range(1, 7)));
			}
			Assert.That(avoided.Value.Rank, Is.EqualTo(1));
			Assert.That(RacePrediction.GetValueBetText(results, 1.26), Is.EqualTo("割安買い(1.26以上) 8番"));
		}

		[Test]
		public void PairsAreOrderedByValueAndDividedByPredictedClosing()
		{
			var race = new ValueRace("r1", new DateTime(2026, 12, 20), "東京", true, "良", 1600, 3, false,
				Enumerable.Range(1, 3).Select(x => new ValueRun { Horse = $"h{x}", Umaban = x * 2, Features = [] }).ToArray());
			race.Odds[(RaceOdds.Now, 4)] = new() { [204] = (2, double.NaN), [206] = (4, double.NaN), [406] = (4, double.NaN) };
			var rows = new ValuePair.Rows([(0, 1), (0, 2), (1, 2)], [0.5, 0.25, 0.25], []);

			var pairs = RacePrediction.CalculatePairs(race, rows, [0, 0, Math.Log(2)], [Math.Log(2), 0, 0]);

			Assert.That(pairs.Select(x => (x.Name, x.Odds)), Is.EqualTo(new[] { ("4-6", 4d), ("2-6", 4d), ("2-4", 2d) }));
			// 当たる確率は 0.5・0.25・0.5 を合計 1 に、予想した確定の確率は 1・0.25・0.25 を合計 1 に直した値
			Assert.That(pairs.Select(x => x.Rate), Is.EqualTo(new[] { 0.4, 0.2, 0.4 }).Within(1e-12));
			Assert.That(pairs.Select(x => x.Value), Is.EqualTo(new[] { 2.4, 1.2, 0.6 }).Within(1e-12));
		}

		[TestCase(1.47, 2, "")]
		[TestCase(1.2, 3, "")]
		[TestCase(2.1, 0, "馬連 見送り")]
		public void AllPairsOverLineAreBought(double line, int count, string message)
		{
			PairPrediction[] pairs = [new(1, 5, 30, 0.05, 2), new(2, 3, 12, 0.1, 1.47), new(1, 2, 5, 0.2, 1.2), new(3, 5, 9, 0.1, 0.9)];

			var result = RacePrediction.GetPairBets(pairs, line);

			Assert.That(result.Bets, Is.EqualTo(pairs.Take(count)));
			Assert.That(result.Message, Is.EqualTo(message));
		}

		[Test]
		public void RaceWithoutPairsIsOutOfScope()
		{
			var (bets, message) = RacePrediction.GetPairBets([], 1.47);

			Assert.That(bets, Is.Empty);
			Assert.That(message, Is.EqualTo("馬連 対象外"));
		}

		private static readonly string[] OddsWithLongShot= { "2.0", "4.0", "6.0", "8.0", "10.0", "15.0", "20.0", "500.0" };

		private static RaceDetail[] Race(params string[] odds) => RaceOf("G1古", odds);

		private static RaceDetail[] RaceOf(string grade, params string[] odds)
		{
			var race = new Race(new Dictionary<string, object> { ["開催日"] = "2026/12/20", ["ﾗﾝｸ1"] = grade, ["馬場"] = "芝", ["距離"] = "2000" });
			return odds.Select((x, i) =>
			{
				// new Oikiri(x) はキーをインデクサで読むため、値は空でも追い切りのキーをすべて入れる
				var row = new[]
				{
					"乗り役", "時間1", "時間2", "時間3", "時間4", "時間5",
					"時間評価1", "時間評価2", "時間評価3", "時間評価4", "時間評価5", "脚色", "評価",
				}.ToDictionary(k => k, k => (object)"");
				row["生年月日"] = "2023/04/01";
				row["馬番"] = (i + 1).ToString();
				row["単勝"] = x;
				return new RaceDetail(row, race);
			}).ToArray();
		}
	}
}
