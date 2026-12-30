using System;
using System.Collections.Generic;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class ValueMarketTests
	{
		// 3 番と 4 番は同じオッズ
		private static readonly double[] Win = [2, 4, 8, 8, 16, 20, 30, 50];

		[Test]
		public void GapsMatchHandCalculation()
		{
			var values = GetValues(CreateOdds(8), 8);
			var market = ValueHistory.GetMarket(Win);

			var rates = Enumerable.Range(1, 8).Select(x => 1 / ((Low(x) + High(x)) / 2)).ToArray();
			var places = rates.Select((x, i) => Math.Log(x / rates.Sum() * 3 / GetTopRate(market, i, 3))).ToArray();
			Assert.That(values["ずれ_複勝"], Is.EqualTo(places).Within(1e-5));
			Assert.That(values["ずれ_複勝_順位"], Is.EqualTo(places.Select(x => places.Count(y => y <= x) / 8d)).Within(1e-6));

			var pairs = (from a in Enumerable.Range(1, 8) from b in Enumerable.Range(a + 1, 8 - a) select (a, b, rate: 1 / Quinella(a, b))).ToArray();
			var quinellas = market.Select((_, i) => Math.Log(pairs.Where(x => x.a == i + 1 || x.b == i + 1).Sum(x => x.rate) / pairs.Sum(x => x.rate) / GetTopRate(market, i, 2))).ToArray();
			Assert.That(values["ずれ_馬連"], Is.EqualTo(quinellas).Within(1e-5));
			Assert.That(values["ずれ_馬連_順位"], Is.EqualTo(quinellas.Select(x => quinellas.Count(y => y <= x) / 8d)).Within(1e-6));
		}

		[Test]
		public void PlaceGapUsesTwoPlacesUpToSevenHorses()
		{
			var market = ValueHistory.GetMarket(Win.Take(7));
			var rates = Enumerable.Range(1, 7).Select(x => 1 / ((Low(x) + High(x)) / 2)).ToArray();

			Assert.That(GetValues(CreateOdds(7), 7)["ずれ_複勝"], Is.EqualTo(rates.Select((x, i) => Math.Log(x / rates.Sum() * 2 / GetTopRate(market, i, 2)))).Within(1e-5));
		}

		[Test]
		public void MovesCompareNowWithEachPoint()
		{
			var odds = CreateOdds(8);
			// 60 分前は 1 番と 2 番の人気が逆、20 分前は 4 番が 3 番より上、30 分前は 1 番の単勝が無い
			odds[(60, 1)] = ToTable([4, 2, 8, 8, 16, 20, 30, 50]);
			odds[(30, 1)] = ToTable([double.NaN, 2, 8, 8, 16, 20, 30, 50]);
			odds[(20, 1)] = ToTable([2, 4, 9, 8, 16, 20, 30, 50]);
			odds[(60, 2)] = ToTable(Enumerable.Range(1, 8).Select(x => Low(x) * 2).ToArray());

			var values = GetValues(odds, 8);

			Assert.That(values["動き_単勝_60分前"].Take(3), Is.EqualTo(new[] { Math.Log(0.5), Math.Log(2), 0 }).Within(1e-6));
			Assert.That(values["動き_複勝_60分前"], Is.All.EqualTo(Math.Log(0.5)).Within(1e-6));
			Assert.That(values["動き_人気_60分前"], Is.EqualTo(new[] { -1, 1, 0, 0, 0, 0, 0, 0 }));
			Assert.That(values["動き_単勝_30分前"][0], Is.NaN);
			Assert.That(values["動き_人気_30分前"], Is.EqualTo(new[] { double.NaN, 1, 1, 1, 1, 1, 1, 1 }));
			Assert.That(values["動き_人気_20分前"], Is.EqualTo(new[] { 0, 0, -1, 1, 0, 0, 0, 0 }));
		}

		[Test]
		public void ShapesMatchHandCalculation()
		{
			var values = GetValues(CreateOdds(8), 8);
			var p = ValueHistory.GetMarket(Win);

			Assert.That(values["形_1番人気"], Is.All.EqualTo(p[0]).Within(1e-6));
			Assert.That(values["形_上位3頭"], Is.All.EqualTo(p[0] + p[1] + p[2]).Within(1e-6));
			Assert.That(values["形_偏り"], Is.All.EqualTo(p.Sum(x => x * x)).Within(1e-6));
			Assert.That(values["形_上との差"], Is.EqualTo(p.Select((x, i) => i == 0 ? double.NaN : p[i - 1] - x)).Within(1e-6));
			Assert.That(values["形_下との差"], Is.EqualTo(p.Select((x, i) => i == 7 ? double.NaN : x - p[i + 1])).Within(1e-6));
		}

		// 取れなかった時点・券種は、その列だけ欠損にする
		[Test]
		public void MissingPointsAndTypesLeaveOnlyTheirColumnsEmpty()
		{
			var odds = CreateOdds(8);
			odds.Remove((RaceOdds.Now, 4));

			var values = GetValues(odds, 8);

			var missing = ValueMarket.Columns.Where(x => x.StartsWith("動き") || x.StartsWith("ずれ_馬連")).ToArray();
			Assert.That(values.Where(x => x.Value.All(double.IsNaN)).Select(x => x.Key), Is.EquivalentTo(missing));
		}

		// 行が少なく分岐できないので、回帰は学習した変化の平均を返す
		[Test]
		public void DriftIsLearnedOnlyFromRacesWithAllFinalOdds()
		{
			double[] final = [3, 3, 8, 8, 16, 20, 30, 50];
			ValueRace[] races = [CreateRace("r1", 8, i => final[i]), CreateRace("r2", 8, i => i == 0 ? double.NaN : 5)];
			var odds = races.ToDictionary(x => x.RaceId, _ => CreateOdds(8));
			var data = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, odds);

			using var model = STEP3Trainer.FitDrift(data, data.Rows.Length);

			var market = ValueHistory.GetMarket(Win);
			var expected = final.Select((x, i) => Math.Log(1 / x / final.Sum(y => 1 / y) / market[i])).Average();
			Assert.That(model.Predict(ValueMarket.CreateDriftMatrix(data.Matrix, data.Offsets, [0]), ValueHistory.Columns.Length + 1), Is.EqualTo(new[] { expected }).Within(1e-5));
		}

		private static double Low(int umaban) => 1.1 + umaban * umaban * 0.3;

		private static double High(int umaban) => Low(umaban) + 1;

		private static double Quinella(int a, int b) => a * b + 3;

		/// <param name="values">馬番順の値</param>
		private static Dictionary<int, (double, double)> ToTable(double[] values) => values.Select((x, i) => (x, i)).ToDictionary(x => x.i + 1, x => (x.x, double.NaN));

		private static RaceOdds CreateOdds(int heads) => new()
		{
			[(RaceOdds.Now, 1)] = ToTable(Win.Take(heads).ToArray()),
			[(RaceOdds.Now, 2)] = Enumerable.Range(1, heads).ToDictionary(x => x, x => (Low(x), High(x))),
			// 取消の 9 番との組も入れておく
			[(RaceOdds.Now, 4)] = (from a in Enumerable.Range(1, 8) from b in Enumerable.Range(a + 1, 9 - a) select (a, b)).ToDictionary(x => x.a * 100 + x.b, x => (Quinella(x.a, x.b), double.NaN)),
		};

		/// <summary>全部の着順を足し上げた、i 番目の馬が places 着以内に入る確率</summary>
		private static double GetTopRate(double[] p, int i, int places)
		{
			double Next(int[] done, double rate) => done.Length == places
				? 0
				: Enumerable.Range(0, p.Length).Except(done).Sum(x => (rate * p[x] / (1 - done.Sum(d => p[d]))) is var r && x == i ? r : Next([.. done, x], r));
			return Next([], 1);
		}

		/// <summary>1 レースを学習データにしたときの、列ごとの馬番順の値</summary>
		private static Dictionary<string, double[]> GetValues(RaceOdds odds, int heads)
		{
			ValueRace[] races = [CreateRace("r1", heads, _ => 5)];
			var data = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, new() { ["r1"] = odds });
			var order = Enumerable.Range(0, heads).OrderBy(i => data.Rows[i].Umaban).ToArray();
			return ValueMarket.Columns.ToDictionary(c => c, c => order.Select(i => (double)data.Matrix[i * ValueHistory.Columns.Length + Array.IndexOf(ValueHistory.Columns, c)]).ToArray());
		}

		// 行は馬 ID 順に並ぶので、馬番と逆の順にして取り違えに気づけるようにする
		private static ValueRace CreateRace(string raceid, int heads, Func<int, double> final) => new(raceid, new DateTime(2020, 6, 1), "東京", true, "良", 1600, heads, false,
			Enumerable.Range(0, heads).Select(i => new ValueRun
			{
				Horse = $"h{9 - i}",
				Umaban = i + 1,
				Finish = i + 1,
				Odds = final(i),
				Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length],
			}).ToArray());
	}
}
