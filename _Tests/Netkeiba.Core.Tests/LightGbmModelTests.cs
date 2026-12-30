using System;
using System.Linq;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class LightGbmModelTests
	{
		private const int Columns = 3;
		private const string Parameters = "objective=binary learning_rate=0.1 num_leaves=7 min_data_in_leaf=20 verbosity=-1 num_threads=2 seed=1";

		private float[] _data = [];
		private float[] _labels = [];
		private double[] _offsets = [];

		// 目的変数は「出発点 + 1 列目」で決まり、出発点だけでは当てきれない
		[OneTimeSetUp]
		public void SetUp()
		{
			var random = new Random(1);
			_offsets = Enumerable.Range(0, 2000).Select(_ => random.NextDouble() * 2 - 1).ToArray();
			_data = Enumerable.Range(0, 2000 * Columns).Select(_ => (float)(random.NextDouble() * 4 - 2)).ToArray();
			_labels = _offsets.Select((z, i) => random.NextDouble() < Sigmoid(z + _data[i * Columns]) ? 1f : 0f).ToArray();
		}

		[Test]
		public void TrainingImprovesOnInitScore()
		{
			using var model = LightGbmModel.Train(Parameters, 50, new(_data, _labels, _offsets)).Model;

			var scores = model.Predict(_data, Columns);

			Assert.That(Loss(scores), Is.LessThan(Loss(new double[scores.Length]) - 0.05));
		}

		[Test]
		public void ReloadedModelPredictsSameValues()
		{
			using var model = LightGbmModel.Train(Parameters, 20, new(_data, _labels, _offsets)).Model;
			using var reloaded = new LightGbmModel(model.Text);

			Assert.That(reloaded.Predict(_data, Columns), Is.EqualTo(model.Predict(_data, Columns)));
		}

		[Test]
		public void ValidationStopsAtBestIteration()
		{
			var half = 1000;
			var random = new Random(2);
			// 10 頭ずつのレースで、出発点 + 1 列目 + ガンベル乱数が最大の馬を勝ち馬にすると、勝率が softmax になる
			var races = Enumerable.Range(0, _offsets.Length).Select(i => i / 10).ToArray();
			var labels = _offsets.Select((z, i) => z + _data[i * Columns] - Math.Log(-Math.Log(random.NextDouble())))
				.Chunk(10).SelectMany(x => x.Select(v => v == x.Max() ? 1f : 0f)).ToArray();

			var (model, iterations) = LightGbmModel.Train(Parameters.Replace("binary", "custom"), 1000,
				new(_data.AsSpan(0, half * Columns), labels.AsSpan(0, half), _offsets.AsSpan(0, half), races.AsSpan(0, half)),
				new(_data.AsSpan(half * Columns), labels.AsSpan(half), _offsets.AsSpan(half), races.AsSpan(half)));
			using (model)
			{
				Assert.That(iterations, Is.InRange(1, 900));
				var trained = model.Predict(_data.AsSpan(half * Columns), Columns).Select((x, i) => _offsets[half + i] + x).ToArray();
				Assert.That(LightGbmModel.GetLoss(trained, labels.AsSpan(half), races.AsSpan(half)),
					Is.LessThan(LightGbmModel.GetLoss(_offsets.AsSpan(half), labels.AsSpan(half), races.AsSpan(half)) - 0.05));
			}
		}

		// 2 レース目は 2 頭の同着
		[Test]
		public void GradientsMatchNumericalDerivatives()
		{
			double[] scores = [0.5, -1, 0.2, 1.5, 0, -0.7, 0.3];
			float[] labels = [0, 1, 0, 0.5f, 0, 0.5f, 0];
			int[] races = [3, 3, 3, 8, 8, 8, 8];
			const double step = 1e-3;
			double Loss(int row, double shift) => 2 * LightGbmModel.GetLoss(scores.Select((x, i) => i == row ? x + shift : x).ToArray(), labels, races);

			var (gradients, hessians) = LightGbmModel.GetGradients(scores, labels, races);

			var rows = Enumerable.Range(0, scores.Length).ToArray();
			Assert.That(gradients, Is.EqualTo(rows.Select(i => (Loss(i, step) - Loss(i, -step)) / (2 * step))).Within(1e-5));
			Assert.That(hessians, Is.EqualTo(rows.Select(i => (Loss(i, step) - 2 * Loss(i, 0) + Loss(i, -step)) / (step * step))).Within(1e-5));
		}

		[Test]
		public void PredictRejectsWrongColumnCount()
		{
			using var model = LightGbmModel.Train(Parameters, 5, new(_data, _labels, _offsets)).Model;

			Assert.That(() => model.Predict(_data, Columns - 1), Throws.InvalidOperationException);
		}

		private static double Sigmoid(double z) => 1 / (1 + Math.Exp(-z));

		private double Loss(double[] scores) => scores.Select((s, i) => Math.Log(1 + Math.Exp(_offsets[i] + s)) - _labels[i] * (_offsets[i] + s)).Average();
	}
}
