using System;
using System.Linq;

namespace Netkeiba.Models
{
	/// <summary>馬連の組の割安度モデルの特徴量を作る。学習と予想の両方がここを通る</summary>
	/// <remarks>式は docs/research/netkeiba-value-pair.md。列の順は LightGBM の feature_fraction の結果を変えるので並べ替えない</remarks>
	public static class ValuePair
	{
		// 2 着の確率を勝率から出すときの指数。2010 年からの 1・2 着の対数尤度が最大の値で、2021 年以降はどの年までのデータで求めても変わらない
		private const double Lambda = 0.86;

		private static readonly string[] RateNames = ["log割安度", "log勝率", "log市場", "log3着内比"];

		/// <summary>1 頭ごとの特徴量のうち、和と差を使う列</summary>
		private static readonly string[] HorseNames =
		[
			"差_馬_1着_近5走", "差_馬_3着内_全走", "差_馬_着順_近5走", "差_馬_勝ち馬差_近5走", "差_騎手_1着", "差_調教師_1着", "差_生産者_1着", "差_父×距離_1着",
			"AvgFinishPosition5", "AvgRating", "Age", "RestDays", "DistanceDiff", "ずれ_複勝", "ずれ_馬連", "動き_単勝_30分前",
			"Tuka", "差_馬_前半位置_近5走",
		];
		private static readonly int[] HorseIndexes = HorseNames.Select(x => Array.IndexOf(ValueHistory.Columns, x)).ToArray();

		/// <summary>特徴量の列名（学習の列順）</summary>
		public static string[] Columns { get; } =
		[
			"log_q_pre", "組人気", "単勝市場とのずれ", "log_C比", "頭数",
			.. RateNames.Concat(HorseNames).SelectMany(x => new[] { $"和_{x}", $"差_{x}" }),
			"共通_差", "共通_数", "直接_差", "直接_数",
		];

		/// <summary>1 レースの組の行。Pairs は race.Targets の位置の組で A は B より馬番が小さく、Market は今回の馬連の市場の確率、Matrix は行優先の Columns の値</summary>
		public record Rows((int A, int B)[] Pairs, double[] Market, float[] Matrix);

		/// <summary>1 レースの組を、小さい馬番・大きい馬番の順に並べて返す。race.Odds の馬連が 1 組でも欠けていれば空を返す</summary>
		/// <param name="rates">race.Targets の順の、割安度モデルの勝率</param>
		/// <param name="values">race.Targets の順の割安度</param>
		/// <param name="features">race.Targets の順の、ValueHistory.Columns の行を並べた行列</param>
		public static Rows Create(ValueHistory history, ValueRace race, double[] rates, double[] values, ReadOnlySpan<float> features)
		{
			var order = Enumerable.Range(0, race.Targets.Length).OrderBy(i => race.Targets[i].Umaban).ToArray();
			var pairs = order.SelectMany((a, i) => order.Skip(i + 1).Select(b => (A: a, B: b))).ToArray();
			var market = GetMarket(race, pairs, RaceOdds.Now);
			if (market.Any(double.IsNaN)) return new([], [], []);

			var wins = race.Targets.Select(x => x.Market).ToArray();
			var (pairRates, pairWins) = (GetRates(rates, pairs), GetRates(wins, pairs));
			var (top3, marketTop3) = (GetTop3(rates), GetTop3(wins));
			var horses = new double[race.Targets.Length][];
			for (var i = 0; i < horses.Length; i++)
			{
				var row = features.Slice(i * ValueHistory.Columns.Length, ValueHistory.Columns.Length);
				horses[i] = new double[RateNames.Length + HorseIndexes.Length];
				horses[i][0] = Math.Log(values[i]);
				horses[i][1] = Math.Log(rates[i]);
				horses[i][2] = Math.Log(wins[i]);
				horses[i][3] = Math.Log(top3[i] / marketTop3[i]);
				for (var c = 0; c < HorseIndexes.Length; c++) horses[i][RateNames.Length + c] = row[HorseIndexes[c]];
			}
			var meets = history.GetHeadToHeads(race, pairs);

			var matrix = pairs.SelectMany((p, i) =>
			{
				// 差は人気の馬 − 人気の無い馬。馬番の順のままだと、向きに意味が無くなる
				var sign = wins[p.A] >= wins[p.B] ? 1 : -1;
				var (a, b, meet) = (horses[p.A], horses[p.B], meets[i]);
				return (double[])
				[
					Math.Log(market[i]),
					1 + market.Where((x, j) => market[i] < x || x == market[i] && j < i).Count(),
					Math.Log(market[i] / pairWins[i]),
					Math.Log(pairRates[i] / market[i]),
					race.Targets.Length,
					.. a.Zip(b).SelectMany(x => new[] { x.First + x.Second, (x.First - x.Second) * sign }),
					meet.CommonGap * sign, meet.CommonCount, meet.DirectGap * sign, meet.DirectCount,
				];
			}).Select(x => (float)x).ToArray();
			return new(pairs, market, matrix);
		}

		/// <summary>minutes 分前の馬連のオッズを、pairs の合計で 1 の確率にする。1 組でも欠けていれば全部欠損</summary>
		public static double[] GetMarket(ValueRace race, (int A, int B)[] pairs, int minutes)
		{
			var inverses = pairs.Select(x => 1 / GetOdds(race, x, minutes)).ToArray();
			var sum = inverses.Sum();
			return inverses.Select(x => x / sum).ToArray();
		}

		/// <summary>1 組の馬連のオッズ。取れていなければ欠損</summary>
		public static double GetOdds(ValueRace race, (int A, int B) pair, int minutes) =>
			race.Odds.Get(minutes, 4, race.Targets[pair.A].Umaban * 100 + race.Targets[pair.B].Umaban).Low;

		/// <summary>勝率 p から、組が 1・2 着になる確率を出す（2 着の確率は、勝率の lambda 乗を残りの馬で割る Harville 式）</summary>
		public static double[] GetRates(double[] p, (int A, int B)[] pairs, double lambda = Lambda)
		{
			var seconds = p.Select(x => Math.Pow(x, lambda)).ToArray();
			var sum = seconds.Sum();
			double Get(int first, int second) => p[first] * seconds[second] / (sum - seconds[first]);
			return pairs.Select(x => Get(x.A, x.B) + Get(x.B, x.A)).ToArray();
		}

		private static double[] GetTop3(double[] p)
		{
			var (p2, p3) = RacePredictionExtension.Harville(p);
			return p.Select((x, i) => x + p2[i] + p3[i]).ToArray();
		}
	}
}
