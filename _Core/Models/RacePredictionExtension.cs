using System;
using System.Linq;
using TBird.Core;

namespace Netkeiba.Models
{
	public static class RacePredictionExtension
	{
		/// <summary>グレーの馬と値の無い馬を除いて順位を付け、除いた馬の Rank は 0 のまま残す</summary>
		public static void CalculateRank(this RacePrediction[] results, Func<RacePrediction, RaceScore> func)
		{
			results.Where(x => !x.IsAvoid && !float.IsNaN(func(x).Score)).OrderByDescending(x => func(x).Score).ForEach((x, i) =>
				func(x).Rank = i + 1
			);
		}

		/// <summary>行ごとの値を、レースごとに合計 1 の勝率にする</summary>
		/// <param name="races">行ごとのレースの番号。同じレースの行は続いている前提</param>
		public static double[] Softmax(ReadOnlySpan<double> values, ReadOnlySpan<int> races)
		{
			var results = new double[values.Length];
			for (int start = 0, end; start < values.Length; start = end)
			{
				var max = values[start];
				for (end = start + 1; end < values.Length && races[end] == races[start]; end++) max = Math.Max(max, values[end]);

				var sum = 0d;
				// 値が大きくても指数が無限大にならないよう、最大値を引く
				for (var i = start; i < end; i++) sum += results[i] = Math.Exp(values[i] - max);
				for (var i = start; i < end; i++) results[i] /= sum;
			}
			return results;
		}

		/// <summary>モデルの確率と、割安度（モデルの確率 ÷ 予想した確定時の市場の確率）を返す。どちらの確率もレース内で合計 1 に直す</summary>
		/// <param name="offsets">今回の市場の確率の対数</param>
		/// <param name="scores">モデルの出力（offsets に足す値）</param>
		/// <param name="drifts">予想した確定までの変化 log(確定の市場の確率 ÷ 今回の市場の確率)</param>
		/// <param name="races">Softmax に渡すレースの番号</param>
		public static (double[] Rates, double[] Values) GetValues(double[] offsets, double[] scores, double[] drifts, ReadOnlySpan<int> races)
		{
			var rates = Softmax(offsets.Zip(scores, (x, y) => x + y).ToArray(), races);
			var closings = Softmax(offsets.Zip(drifts, (x, y) => x + y).ToArray(), races);
			return (rates, rates.Zip(closings, (x, y) => x / y).ToArray());
		}

		/// <summary>市場の勝率を、変化の回帰に渡す対数オッズにする</summary>
		public static double Logit(double p)
		{
			p = Math.Clamp(p, 1e-5, 1 - 1e-5);
			return Math.Log(p / (1 - p));
		}

		/// <summary>モデルごとの出力から、行ごとの平均を返す</summary>
		public static double[] AverageScores(double[][] scores)
		{
			return Enumerable.Range(0, scores[0].Length).Select(i => scores.Average(x => x[i])).ToArray();
		}

		/// <summary>1 着確率 p1 から Harville 式（q2 = q3 = p1）で 2 着確率 P2・3 着確率 P3 を返す</summary>
		/// <remarks>O(頭数²) 形: c(j) = p1(j)/(1−p1(j))、P2(i) = p1(i)·(Σc − c(i))、b(j,k) = c(j)·p1(k)/(1−p1(j)−p1(k))、P3(i) = p1(i)·(Σb − Σ_k b(i,k) − Σ_j b(j,i))</remarks>
		public static (double[] P2, double[] P3) Harville(double[] p1)
		{
			var n = p1.Length;
			// 分母 0 は 2 頭以下のレースでだけ起き、その着の組み合わせは存在しないので寄与 0
			static double Div(double a, double d) => d > 0 ? a / d : 0;
			var c = p1.Select(p => Div(p, 1 - p)).ToArray();
			var sumC = c.Sum();
			var row = new double[n];
			var col = new double[n];
			var sumB = 0d;
			for (int j = 0; j < n; j++)
			{
				for (int k = 0; k < n; k++)
				{
					if (j == k) continue;
					var b = Div(c[j] * p1[k], 1 - p1[j] - p1[k]);
					row[j] += b;
					col[k] += b;
					sumB += b;
				}
			}
			var p2 = p1.Select((p, i) => p * (sumC - c[i])).ToArray();
			var p3 = p1.Select((p, i) => p * (sumB - row[i] - col[i])).ToArray();
			return (p2, p3);
		}
	}
}
