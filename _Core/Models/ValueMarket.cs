using System;
using System.Collections.Generic;
using System.Linq;

namespace Netkeiba.Models
{
	/// <summary>1 レースの発走前と確定のオッズ。キーは発走の何分前か（確定は Final）と券種（1 単勝・2 複勝・4 馬連）、値は NetkeibaGetter.ParseNumbers の形</summary>
	public class RaceOdds : Dictionary<(int Minutes, int Type), Dictionary<int, (double Low, double High)>>
	{
		/// <summary>「今」のオッズの分前。予想は発走 10 分前に行う</summary>
		public const int Now = 10;

		/// <summary>確定オッズの分前</summary>
		public const int Final = 0;

		/// <summary>取れていなければ欠損を返す</summary>
		public (double Low, double High) Get(int minutes, int type, int number) =>
			TryGetValue((minutes, type), out var odds) && odds.TryGetValue(number, out var value) ? value : (double.NaN, double.NaN);
	}

	/// <summary>発走前の市場から、券種間のずれ・オッズの動き・売れ方の形の 21 列を作る</summary>
	/// <remarks>式は docs/research/netkeiba-value-market.md</remarks>
	public static class ValueMarket
	{
		/// <summary>「今」より前にオッズを取る、発走の何分前か</summary>
		public static int[] Points { get; } = [60, 30, 20, 15];

		public static string[] Columns { get; } =
		[
			"ずれ_複勝", "ずれ_馬連", "ずれ_複勝_順位", "ずれ_馬連_順位",
			.. new[] { "単勝", "複勝", "人気" }.SelectMany(k => Points.Select(m => $"動き_{k}_{m}分前")),
			"形_1番人気", "形_上位3頭", "形_偏り", "形_上との差", "形_下との差",
		];

		/// <summary>race.Targets の順の、Columns の値。race.Odds と ValueRun.Market から作る</summary>
		public static double[][] GetValues(ValueRace race)
		{
			var umabans = race.Targets.Select(x => x.Umaban).ToArray();
			var market = race.Targets.Select(x => x.Market).ToArray();
			var (p2, p3) = RacePredictionExtension.Harville(market);
			var top2 = market.Select((p, i) => p + p2[i]).ToArray();

			double[] Get(int minutes, int type) => umabans.Select(x => race.Odds.Get(minutes, type, x).Low).ToArray();
			var (win, place) = (Get(RaceOdds.Now, 1), Get(RaceOdds.Now, 2));

			// 7 頭以下は 2 着までが複勝の的中
			var small = market.Length <= 7;
			var placeRates = umabans.Select(x => race.Odds.Get(RaceOdds.Now, 2, x)).Select(x => 2 / (x.Low + x.High)).ToArray();
			var placeSum = placeRates.Where(x => !double.IsNaN(x)).Sum();
			var placeGaps = placeRates.Select((x, i) => Math.Log(x / placeSum * (small ? 2 : 3) / (small ? top2[i] : top2[i] + p3[i]))).ToArray();

			var supports = GetSupports(race.Odds, umabans);
			var quinellaGaps = supports.Select((x, i) => 0 < x ? Math.Log(x / top2[i]) : double.NaN).ToArray();

			var popularity = GetPopularity(win, umabans);
			var points = Points.Select(m => (Win: Get(m, 1), Place: Get(m, 2))).ToArray();
			var pointPopularities = points.Select(x => GetPopularity(x.Win, umabans)).ToArray();

			var sorted = Enumerable.Range(0, market.Length).OrderByDescending(i => market[i]).ThenBy(i => umabans[i]).ToArray();
			var top3 = sorted.Take(3).Sum(i => market[i]);
			var bias = market.Sum(p => p * p);

			return market.Select((p, i) =>
			{
				var at = Array.IndexOf(sorted, i);
				return (double[])
				[
					placeGaps[i], quinellaGaps[i], ValueHistory.GetPercentile(placeGaps[i], placeGaps), ValueHistory.GetPercentile(quinellaGaps[i], quinellaGaps),
					.. points.Select(x => Math.Log(win[i] / x.Win[i])),
					.. points.Select(x => Math.Log(place[i] / x.Place[i])),
					.. pointPopularities.Select(x => popularity[i] - x[i]),
					market[sorted[0]], top3, bias,
					0 < at ? market[sorted[at - 1]] - p : double.NaN,
					at < sorted.Length - 1 ? p - market[sorted[at + 1]] : double.NaN,
				];
			}).ToArray();
		}

		/// <summary>変化の回帰に渡す行列。matrix の rows 番目の行の末尾に、市場の勝率の対数オッズを 1 列足す</summary>
		public static float[] CreateDriftMatrix(ReadOnlySpan<float> matrix, double[] markets, int[] rows)
		{
			var columns = ValueHistory.Columns.Length;
			var results = new float[rows.Length * (columns + 1)];
			for (var i = 0; i < rows.Length; i++)
			{
				matrix.Slice(rows[i] * columns, columns).CopyTo(results.AsSpan(i * (columns + 1)));
				results[i * (columns + 1) + columns] = (float)RacePredictionExtension.Logit(markets[rows[i]]);
			}
			return results;
		}

		/// <summary>馬連の支持率。出走馬どうしの組の 1 ÷ オッズを合計 1 にして、馬ごとに足した値</summary>
		private static double[] GetSupports(RaceOdds odds, int[] umabans)
		{
			var results = new double[umabans.Length];
			for (var i = 0; i < umabans.Length; i++)
			{
				for (var j = i + 1; j < umabans.Length; j++)
				{
					var value = odds.Get(RaceOdds.Now, 4, Math.Min(umabans[i], umabans[j]) * 100 + Math.Max(umabans[i], umabans[j])).Low;
					if (double.IsNaN(value)) continue;
					results[i] += 1 / value;
					results[j] += 1 / value;
				}
			}
			// 1 組を 2 頭に足しているので、組の合計は半分
			var sum = results.Sum() / 2;
			return results.Select(x => x / sum).ToArray();
		}

		/// <summary>人気順。同じオッズは馬番順で、欠損の馬は数えない</summary>
		private static double[] GetPopularity(double[] odds, int[] umabans) => odds
			.Select((x, i) => double.IsNaN(x) ? double.NaN : 1 + odds.Where((o, j) => o < x || o == x && umabans[j] < umabans[i]).Count())
			.ToArray();
	}
}
