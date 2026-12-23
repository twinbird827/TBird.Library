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
			var (model, iterations) = LightGbmModel.Train(Parameters, 1000,
				new(_data.AsSpan(0, half * Columns), _labels.AsSpan(0, half), _offsets.AsSpan(0, half)),
				new(_data.AsSpan(half * Columns), _labels.AsSpan(half), _offsets.AsSpan(half)));
			using (model)
			{
				Assert.That(iterations, Is.InRange(1, 900));
			}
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
