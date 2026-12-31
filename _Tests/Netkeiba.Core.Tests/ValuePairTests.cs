using System;
using System.Collections.Generic;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class ValuePairTests
	{
		private static readonly double[] Win = [2, 4, 8, 16, 32];
		private static readonly double[] Rates = [0.1, 0.4, 0.2, 0.25, 0.05];
		private static readonly double[] Values = [0.5, 1.5, 0.9, 1.2, 0.8];

		[TestCase(1)]
		[TestCase(0.86)]
		public void PairRatesMatchHandCalculation(double lambda)
		{
			var pairs = (from a in Enumerable.Range(0, 5) from b in Enumerable.Range(a + 1, 4 - a) select (a, b)).ToArray();

			var rates = ValuePair.GetRates(Rates, pairs, lambda);

			double Second(int first, int second) => Math.Pow(Rates[second], lambda) / Enumerable.Range(0, 5).Where(x => x != first).Sum(x => Math.Pow(Rates[x], lambda));
			Assert.That(rates, Is.EqualTo(pairs.Select(x => Rates[x.a] * Second(x.a, x.b) + Rates[x.b] * Second(x.b, x.a))).Within(1e-12));
			Assert.That(rates.Sum(), Is.EqualTo(1).Within(1e-12));
			if (lambda == 1)
			{
				var (p2, _) = RacePredictionExtension.Harville(Rates);
				Assert.That(Enumerable.Range(0, 5).Select(i => pairs.Zip(rates).Where(x => x.First.a == i || x.First.b == i).Sum(x => x.Second)), Is.EqualTo(Rates.Select((x, i) => x + p2[i])).Within(1e-12));
			}
		}

		// 馬番 1 が 1 番人気で、馬番が大きいほど人気が無い
		[Test]
		public void GapsAreFavoriteMinusOther()
		{
			var forward = GetRows(Win);
			var backward = GetRows(Win.Reverse().ToArray());

			// 1-2 の組は、市場が逆順だと 2 番の方が人気になる
			Assert.That(forward["差_log勝率"][0], Is.EqualTo(Math.Log(Rates[0] / Rates[1])).Within(1e-6));
			Assert.That(backward["差_log勝率"][0], Is.EqualTo(Math.Log(Rates[1] / Rates[0])).Within(1e-6));
			Assert.That(backward["和_log勝率"][0], Is.EqualTo(Math.Log(Rates[1] * Rates[0])).Within(1e-6));
			Assert.That(forward["差_log市場"], Is.All.GreaterThan(0));
			Assert.That(backward["差_log市場"], Is.All.GreaterThan(0));
			Assert.That(GetRows([5, 5, 5, 5, 5])["差_log勝率"][0], Is.EqualTo(Math.Log(Rates[0] / Rates[1])).Within(1e-6));
			// h1 は 6/1 に h2 より 1 秒速い。共通の相手 c より、h1 は 2 秒、h2 は 1 秒速い
			Assert.That(forward["直接_差"][0], Is.EqualTo(1 / 6d).Within(1e-6));
			Assert.That(backward["直接_差"][0], Is.EqualTo(-1 / 6d).Within(1e-6));
			Assert.That(forward["共通_差"][0], Is.EqualTo(1 / 6d).Within(1e-6));
			Assert.That(backward["共通_差"][0], Is.EqualTo(-1 / 6d).Within(1e-6));
		}

		[Test]
		public void MarketColumnsMatchHandCalculation()
		{
			var rows = GetRows(Win);
			var market = Pairs.Select(x => 1 / Quinella(x.A, x.B)).ToArray();
			market = market.Select(x => x / market.Sum()).ToArray();
			var indexes = Pairs.Select(x => (x.A - 1, x.B - 1)).ToArray();

			Assert.That(rows["log_q_pre"], Is.EqualTo(market.Select(x => Math.Log(x))).Within(1e-6));
			Assert.That(rows["組人気"], Is.EqualTo(market.Select((x, i) => 1d + market.Where((y, j) => x < y || x == y && j < i).Count())));
			Assert.That(rows["組人気"], Is.Unique);
			Assert.That(rows["単勝市場とのずれ"], Is.EqualTo(ValuePair.GetRates(ValueHistory.GetMarket(Win), indexes).Select((x, i) => Math.Log(market[i] / x))).Within(1e-5));
			Assert.That(rows["log_C比"], Is.EqualTo(ValuePair.GetRates(Rates, indexes).Select((x, i) => Math.Log(x / market[i]))).Within(1e-5));
			Assert.That(rows["頭数"], Is.All.EqualTo(5));
		}

		// 対象は 2020/06/20。タイムの 0 は、走ったがタイムが無いことを表す
		[TestCase("2020/06/16", false, 95, 96, 98, 1 / 6d, 1, 1 / 6d, 1)]
		[TestCase("2020/06/17", false, 95, 96, 98, double.NaN, 0, double.NaN, 0)]
		[TestCase("2018/06/21", false, 95, 96, 98, 1 / 6d, 1, 1 / 6d, 1)]
		[TestCase("2018/06/20", false, 95, 96, 98, double.NaN, 0, double.NaN, 0)]
		[TestCase("2020/06/01", true, 95, 96, 98, double.NaN, 0, double.NaN, 0)]
		[TestCase("2020/06/01", false, 0, 96, 98, double.NaN, 0, double.NaN, 0)]
		[TestCase("2020/06/01", false, 95, 96, 0, double.NaN, 0, 1 / 6d, 1)]
		// 1 回の差は 3 秒で切る
		[TestCase("2020/06/01", false, 95, 105, 96, 4 / 6d, 1, 3 / 6d, 1)]
		public void HeadToHeadUsesOnlyFlatTimedRunsInWindow(string date, bool jump, double h1, double h2, double c, double common, int commonCount, double direct, int directCount)
		{
			var target = CreateTarget(Win);
			// 特徴量があると、年をまたぐ日付で見込みの回帰の学習が始まり、行が足りずに落ちる
			ValueRun Past(string horse, int umaban, double time) => new() { Horse = horse, Umaban = umaban, Finish = umaban, Time = time };
			var past = new ValueRace("a1", DateTime.Parse(date), "東京", true, "良", 1600, 3, jump, [Past("h1", 1, h1), Past("h2", 2, h2), Past("c", 3, c)]);
			// 対象より後の走は、学習では集計に入っている
			var later = CreateRace("z1", "2020/07/20", false, ("h1", 95), ("h2", 99), ("c", 95));
			var history = new ValueHistory([past, target, later, CreateRace("z2", "2020/08/20", false, ("h1", 95), ("h2", 99))], ValueHistory.DefaultGapDays);

			var result = history.GetHeadToHeads(target, [(0, 1)]).Single();

			Assert.That(new[] { result.CommonGap, result.DirectGap }, Is.EqualTo(new[] { common, direct }).Within(1e-9));
			Assert.That((result.CommonCount, result.DirectCount), Is.EqualTo((commonCount, directCount)));
		}

		[Test]
		public void RaceWithMissingQuinellaIsEmpty()
		{
			var target = CreateTarget(Win);
			target.Odds[(RaceOdds.Now, 4)].Remove(405);
			var data = Train(target);

			Assert.That(Create(data).Pairs, Is.Empty);

			target.Odds.Remove((RaceOdds.Now, 4));
			Assert.That(Create(data).Pairs, Is.Empty);
		}

		[Test]
		public void PredictionUsesSameValuesAsTraining()
		{
			var trained = Create(Train(CreateTarget(Win)));

			var target = CreateTarget(Win);
			var history = new ValueHistory(CreatePasts(), ValueHistory.DefaultGapDays);
			var features = history.GetFeatures(target).SelectMany(x => x).ToArray();
			var predicted = ValuePair.Create(history, target, Rates, Values, features);

			Assert.That(predicted.Pairs, Is.EqualTo(trained.Pairs));
			Assert.That(predicted.Matrix, Is.EqualTo(trained.Matrix));
		}

		[Test]
		public void FinalQuinellaDoesNotChangeColumns()
		{
			var target = CreateTarget(Win);
			target.Odds[(RaceOdds.Final, 4)] = target.Odds[(RaceOdds.Now, 4)].ToDictionary(x => x.Key, x => (x.Value.Low * x.Key, double.NaN));

			Assert.That(Create(Train(target)).Matrix, Is.EqualTo(Create(Train(CreateTarget(Win))).Matrix));
		}

		private static readonly (int A, int B)[] Pairs = (from a in Enumerable.Range(1, 5) from b in Enumerable.Range(a + 1, 5 - a) select (a, b)).ToArray();

		// 1-4 と 2-3 は同じオッズ
		private static double Quinella(int a, int b) => new double[] { 3, 4, 5, 9, 5, 6, 8, 7, 10, 12 }[Array.IndexOf(Pairs, (a, b))];

		private static ValueRace[] CreatePasts() =>
		[
			CreateRace("a1", "2020/06/01", false, ("h1", 95), ("h2", 96)),
			CreateRace("a2", "2020/06/02", false, ("h1", 95), ("c", 97)),
			CreateRace("a3", "2020/06/03", false, ("h2", 96), ("c", 97)),
		];

		private static (ValueHistory History, STEP3Trainer.TrainingData Data) Train(ValueRace target)
		{
			ValueRace[] races = [.. CreatePasts(), target];
			var history = new ValueHistory(races, ValueHistory.DefaultGapDays);
			return (history, STEP3Trainer.CreateData(history, races, new() { [target.RaceId] = target.Odds }));
		}

		private static ValuePair.Rows Create((ValueHistory History, STEP3Trainer.TrainingData Data) x) => ValuePair.Create(x.History, x.Data.Rows[0].Race, Rates, Values, x.Data.Matrix);

		/// <summary>1 レースを学習データにしたときの、列ごとの組の順の値</summary>
		private static Dictionary<string, double[]> GetRows(double[] win)
		{
			var rows = Create(Train(CreateTarget(win)));
			Assert.That(rows.Pairs.Select(x => (x.A + 1, x.B + 1)), Is.EqualTo(Pairs));
			return ValuePair.Columns.Select((x, c) => (x, c)).ToDictionary(x => x.x, x => rows.Pairs.Select((_, i) => (double)rows.Matrix[i * ValuePair.Columns.Length + x.c]).ToArray());
		}

		/// <param name="win">馬番順の単勝</param>
		private static ValueRace CreateTarget(double[] win)
		{
			var race = new ValueRace("t", new DateTime(2020, 6, 20), "東京", true, "良", 1600, 5, false, Enumerable.Range(1, 5).Select(i => CreateRun($"h{i}", i, 95 + i, win[i - 1])).ToArray());
			race.Odds[(RaceOdds.Now, 1)] = win.Select((x, i) => (x, i)).ToDictionary(x => x.i + 1, x => (x.x, double.NaN));
			race.Odds[(RaceOdds.Now, 4)] = Pairs.ToDictionary(x => x.A * 100 + x.B, x => (Quinella(x.A, x.B), double.NaN));
			return race;
		}

		private static ValueRace CreateRace(string raceid, string date, bool jump, params (string Horse, double Time)[] runs) => new(raceid, DateTime.Parse(date), "東京", true, "良", 1600, runs.Length, jump,
			runs.Select((x, i) => CreateRun(x.Horse, i + 1, x.Time, 5)).ToArray());

		private static ValueRun CreateRun(string horse, int umaban, double time, double odds) => new()
		{
			Horse = horse,
			Umaban = umaban,
			Finish = umaban,
			Odds = odds,
			Time = time,
			Features = Enumerable.Range(0, OptimizedHorseFeatures.GetFeaturesNames().Length).Select(x => (float)(umaban * x % 7)).ToArray(),
		};
	}
}
