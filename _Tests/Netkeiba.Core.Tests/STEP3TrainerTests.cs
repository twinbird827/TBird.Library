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
			var labels = signals.Select(x => random.NextDouble() < 1 / (1 + Math.Exp(-x)) ? 1f : 0f).ToArray();
			var data = new STEP3Trainer.TrainingData([], matrix, labels, new double[count]);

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

		// 1 行目: ln2 − ln(4/3) = ln1.5、2 行目: ln4 − ln2 = ln2。平均は ln3 / 2
		[Test]
		public void GetGainMatchesHandCalculation()
		{
			var data = new STEP3Trainer.TrainingData([], [], [0, 1, 0], [5, 0, Math.Log(3)]);

			Assert.That(STEP3Trainer.GetGain(data, [Math.Log(3), -Math.Log(3)], 1), Is.EqualTo(Math.Log(3) / 2 * 1e4).Within(1e-6));
		}
	}
}
