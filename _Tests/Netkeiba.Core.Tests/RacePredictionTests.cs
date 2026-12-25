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
			var results = RacePrediction.CalculatePrediction(Race("2.0", "0", "4.0", "4.0"), new[] { 0d, 0d, 0.5 }, 1.26).ToArray();
			var runners = results.Where(x => x.Detail.Umaban != 2).ToArray();
			var scratched = results.Single(x => x.Detail.Umaban == 2);

			Assert.That(results.Select(x => x.Detail.Umaban), Is.EqualTo(new[] { 1, 2, 3, 4 }));
			Assert.That(runners.Sum(x => x.Win.Score), Is.EqualTo(1f).Within(1e-5f));
			Assert.That(runners.Select(x => x.Win.Rank), Is.EqualTo(new[] { 1, 3, 2 }));
			// モデルの出力が 0 の馬は市場と同じ評価なので割安度 1
			Assert.That(runners[0].Value.Score, Is.EqualTo(1f).Within(1e-5f));
			Assert.That(runners[2].Value.Score, Is.GreaterThan(1f));
			Assert.That(runners[0].EV.Score, Is.EqualTo(runners[0].Win.Score * 2f).Within(1e-5f));
			Assert.That(new[] { scratched.Win.Score, scratched.Top2.Score, scratched.Top3.Score, scratched.EV.Score, scratched.Value.Score, scratched.PlaceBreakEven }, Is.All.NaN);
			Assert.That(new[] { scratched.Win.Rank, scratched.Top2.Rank, scratched.Top3.Rank, scratched.EV.Rank }, Is.All.Zero);
		}

		[Test]
		public void RaceWithoutAnyOddsIsRejected()
		{
			Assert.That(() => RacePrediction.GetRunners(Race("0", "0")), Throws.InvalidOperationException.With.Message.Contains("発売前"));
		}

		// 割安度は 2 番が 1、3 番と 4 番が 1 より大きく、最大は 4 番。1 番は取消
		[TestCase("G1古", 1.1, 4, "割安買い(1.1以上) 4番")]
		[TestCase("G1古", 1.26, 4, "割安買い(1.26以上) 4番")]
		[TestCase("G1古", 3.0, 0, "割安買い(3以上) 見送り")]
		[TestCase("G1障", 1.1, 0, "割安買い 対象外（障害）")]
		[TestCase("未勝利障", 1.1, 0, "割安買い 対象外（障害）")]
		public void OnlyTopValueHorseOverLineIsBought(string grade, double line, int umaban, string text)
		{
			var results = RacePrediction.CalculatePrediction(RaceOf(grade, "0", "2.0", "4.0", "4.0"), new[] { 0d, 0.3, 0.5 }, line).ToArray();

			Assert.That(results.Count(x => 1.1f <= x.Value.Score), Is.EqualTo(2));
			Assert.That(results.Select(x => x.Value.Rank), Is.EqualTo(results.Select(x => x.Detail.Umaban == umaban ? 1 : 0)));
			Assert.That(RacePrediction.GetValueBetText(results, line), Is.EqualTo(text));
		}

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
