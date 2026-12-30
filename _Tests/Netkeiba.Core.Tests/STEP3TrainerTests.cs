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
	}
}
