using System;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class STEP3TrainerTests
	{
		// 3 本が同じモデルになっても、学習も予想もエラーにならない
		[Test]
		public void FitReturnsThreeDifferentModels()
		{
			const int count = 6000;
			var columns = ValueHistory.Columns.Length;
			var random = new Random(1);
			var signals = Enumerable.Range(0, count).Select(_ => random.NextDouble() * 4 - 2).ToArray();
			// feature_fraction で選ばれる列が seed で変わるので、全部の列に「効く値 + 列ごとの雑音」を置く
			var matrix = Enumerable.Range(0, count * columns).Select(i => (float)(signals[i / columns] + random.NextDouble())).ToArray();
			// ガンベル乱数を足して最大の馬を選ぶと、勝率が効く値の softmax になる
			var labels = signals.Select(x => x - Math.Log(-Math.Log(random.NextDouble())))
				.Chunk(10).SelectMany(x => x.Select(v => v == x.Max() ? 1f : 0f)).ToArray();
			var data = new STEP3Trainer.TrainingData([], matrix, labels,
				Enumerable.Repeat(Math.Log(0.1), count).ToArray(), Enumerable.Range(0, count).Select(i => i / 10).ToArray());

			var (texts, gain, iterations) = STEP3Trainer.Fit(data, 4000, count);

			var scores = texts.Select(x =>
			{
				using var model = new LightGbmModel(x);
				return model.Predict(matrix, columns);
			}).ToArray();
			Assert.That(scores, Has.Length.EqualTo(3));
			Assert.That(iterations, Has.Length.EqualTo(3));
			Assert.That(gain, Is.GreaterThan(0));
			Assert.That(scores[0], Is.Not.EqualTo(scores[1]));
			Assert.That(scores[0], Is.Not.EqualTo(scores[2]));
			Assert.That(scores[1], Is.Not.EqualTo(scores[2]));
		}

		// 2 レース目の勝率は 0.5・0.25・0.25 から 0.4・0.4・0.2、3 レース目は 0.5・0.5 から 0.75・0.25 になる。前後のレースは数えない
		[Test]
		public void GetGainMatchesHandCalculation()
		{
			double[] markets = [0.9, 0.1, 0.5, 0.25, 0.25, 0.5, 0.5, 0.3, 0.7];
			var data = new STEP3Trainer.TrainingData([], [], [1, 0, 0, 1, 0, 1, 0, 0, 1], markets.Select(x => Math.Log(x)).ToArray(), [0, 0, 1, 1, 1, 2, 2, 3, 3]);

			var gain = STEP3Trainer.GetGain(data, [0, Math.Log(2), 0, Math.Log(3), 0], 2);

			var expected = Math.Log(0.6 / 0.5) + Math.Log(0.4 / 0.25) + Math.Log(0.8 / 0.75) + 2 * Math.Log(0.75 / 0.5);
			Assert.That(gain, Is.EqualTo(expected / 5 * 1e4).Within(1e-6));
		}

		[Test]
		public void LabelsOfDeadHeatAreShared()
		{
			ValueRace Create(string raceid, params double[] finishes) => new(raceid, new DateTime(2020, 6, 1), "東京", true, "良", 1600, finishes.Length, false,
				finishes.Select((x, i) => new ValueRun { Horse = $"h{i}", Umaban = i + 1, Finish = x, Odds = 5, Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length] }).ToArray());
			ValueRace[] races = [Create("r1", 3, 1, 4, 1, 5), Create("r2", 2, 1, 3, 4, 5)];
			var odds = races.ToDictionary(x => x.RaceId, _ => new RaceOdds { [(RaceOdds.Now, 1)] = Enumerable.Range(1, 5).ToDictionary(x => x, _ => (5d, double.NaN)) });

			var data = STEP3Trainer.CreateData(new ValueHistory(races, 0), races, odds);

			Assert.That(data.Labels, Is.EqualTo(new[] { 0, 0.5f, 0, 0.5f, 0, 0, 1, 0, 0, 0 }));
			Assert.That(data.Offsets, Is.All.EqualTo(Math.Log(0.2)).Within(1e-12));
			Assert.That(data.Races.Chunk(5).Select(x => x.Distinct().Single()), Is.Unique);
		}

		// 組は (1,2)(1,3)(1,4)(1,5)(2,3)(2,4)(2,5)(3,4)(3,5)(4,5) の順。最後の馬は isTarget が false なら行に無い
		[TestCase(new[] { 2.0, 1, 3, 4, 5 }, true, new[] { 1f, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
		[TestCase(new[] { 1.0, 3, 1, 4, 5 }, true, new[] { 0f, 1, 0, 0, 0, 0, 0, 0, 0, 0 })]
		[TestCase(new[] { 1.0, 2, 2, 4, 5 }, true, new[] { 0.5f, 0.5f, 0, 0, 0, 0, 0, 0, 0, 0 })]
		[TestCase(new[] { 1.0, 3, 4, 5, 6, 2 }, false, new float[0])]
		// 1 着同着の片方が行に無いときは、残った 1 着と 2 着以下の組を当たりにしない
		[TestCase(new[] { 1.0, 3, 4, 5, 6, 1 }, false, new float[0])]
		[TestCase(new[] { 1.0, 2, 4, 5, 6, 2 }, false, new[] { 1f, 0, 0, 0, 0, 0, 0, 0, 0, 0 })]
		public void PairLabelsAreSharedByWinningPairs(double[] finishes, bool isTarget, float[] expected)
		{
			var race = new ValueRace("r1", new DateTime(2020, 6, 1), "東京", true, "良", 1600, finishes.Length, false,
				finishes.Select((x, i) => new ValueRun { Horse = $"h{i}", Umaban = i + 1, Finish = x, Odds = 5, Features = i < finishes.Length - 1 || isTarget ? new float[OptimizedHorseFeatures.GetFeaturesNames().Length] : null }).ToArray());
			var count = race.Targets.Length;
			var pairs = (from a in Enumerable.Range(1, count) from b in Enumerable.Range(a + 1, count - a) select a * 100 + b).ToArray();
			var odds = new RaceOdds
			{
				[(RaceOdds.Now, 1)] = Enumerable.Range(1, count).ToDictionary(x => x, _ => (5d, double.NaN)),
				[(RaceOdds.Now, 4)] = pairs.ToDictionary(x => x, _ => (10d, double.NaN)),
				[(RaceOdds.Final, 4)] = pairs.ToDictionary(x => x, x => (x == 102 ? 5d : 10, double.NaN)),
			};
			var history = new ValueHistory([race], 0);
			var data = STEP3Trainer.CreateData(history, [race], new() { ["r1"] = odds });

			var result = STEP3Trainer.CreatePairData(history, data, 0, Enumerable.Repeat(0.2, count).ToArray(), Enumerable.Repeat(1d, count).ToArray());

			Assert.That(result.Data.Labels, Is.EqualTo(expected));
			Assert.That(result.Data.Matrix, Has.Length.EqualTo(expected.Length * ValuePair.Columns.Length));
			Assert.That(result.Data.Offsets, Is.All.EqualTo(Math.Log(0.1)).Within(1e-12));
			// 確定では 1-2 の組だけ半分のオッズなので、確率は 2/11、ほかは 1/11
			Assert.That(result.Drifts, Is.EqualTo(expected.Select((_, i) => Math.Log((i == 0 ? 2 : 1) / 1.1))).Within(1e-6));
		}

		[Test]
		public void FoldPredictionIgnoresResultsOfItsYear()
		{
			const int racesPerYear = 300, heads = 10;
			var random = new Random(1);
			var signals = Enumerable.Range(0, racesPerYear * 3 * heads).Select(_ => random.NextDouble() * 4 - 2).ToArray();
			// isChanged なら、2016 年だけ着順と確定オッズを逆にする
			ValueRace[] CreateRaces(bool isChanged) => Enumerable.Range(0, racesPerYear * 3).Select(r =>
			{
				var year = 2014 + r / racesPerYear;
				var runs = signals[(r * heads)..((r + 1) * heads)].Select(x => isChanged && year == 2016 ? -x : x).ToArray();
				return new ValueRace($"r{r:D4}", new DateTime(year, 1, 1).AddDays(r % racesPerYear), "東京", true, "良", 1600, heads, false,
					runs.Select((x, i) => new ValueRun { Horse = $"h{r:D4}{i}", Umaban = i + 1, Finish = 1 + runs.Count(y => x < y), Odds = 12 - x * 4, Time = 95 - x, Agari = 35 - x, FirstCorner = i + 1, Features = new float[OptimizedHorseFeatures.GetFeaturesNames().Length] }).ToArray());
			}).ToArray();
			var odds = Enumerable.Range(0, racesPerYear * 3).ToDictionary(r => $"r{r:D4}", _ => new RaceOdds { [(RaceOdds.Now, 1)] = Enumerable.Range(1, heads).ToDictionary(x => x, _ => (10d, double.NaN)) });
			var columns = ValueHistory.Columns.Length;
			var matrix = Enumerable.Range(0, signals.Length * columns).Select(i => (float)(signals[i / columns] + random.NextDouble())).ToArray();
			STEP3Trainer.TrainingData Create(bool isChanged)
			{
				var races = CreateRaces(isChanged);
				return STEP3Trainer.CreateData(new ValueHistory(races, 0), races, odds) with { Matrix = matrix };
			}

			var (folds, saved) = (new ValueFolds(), 0);
			var (before, after) = (Create(false), Create(true));
			var expected = STEP3Trainer.PredictFolds(before, folds, () => saved++);
			var actual = STEP3Trainer.PredictFolds(after, new ValueFolds(), () => { });
			var reused = STEP3Trainer.PredictFolds(before, folds, () => saved++);

			Assert.That(after.Labels, Is.Not.EqualTo(before.Labels));
			Assert.That(expected.Start, Is.EqualTo(racesPerYear * 2 * heads));
			Assert.That(expected.Rates.Distinct().Count(), Is.GreaterThan(heads));
			Assert.That(expected.Values, Has.Length.EqualTo(racesPerYear * heads));
			Assert.That(actual.Rates, Is.EqualTo(expected.Rates).Within(1e-9));
			Assert.That(actual.Values, Is.EqualTo(expected.Values).Within(1e-9));
			Assert.That(folds.Years.Keys, Is.EqualTo(new[] { 2016 }));
			Assert.That(saved, Is.EqualTo(1));
			Assert.That(reused.Values, Is.EqualTo(expected.Values));
		}
	}
}
