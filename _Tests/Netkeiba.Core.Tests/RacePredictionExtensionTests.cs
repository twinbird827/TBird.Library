using System;
using System.Collections.Generic;
using System.Linq;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class RacePredictionExtensionTests
	{
		// O(頭数²) の式が、着順の全順列を Plackett-Luce の確率で足し上げた値と一致すること。
		[Test]
		public void HarvilleMatchesPermutationSum()
		{
			var p1 = new[] { 0.3, 0.2, 0.1, 0.25, 0.15 };
			var (p2, p3) = RacePredictionExtension.Harville(p1);

			var exp2 = new double[p1.Length];
			var exp3 = new double[p1.Length];
			foreach (var order in Permutations(Enumerable.Range(0, p1.Length).ToArray()))
			{
				var prob = 1d;
				var rest = 1d;
				foreach (var i in order)
				{
					prob *= p1[i] / rest;
					rest -= p1[i];
				}
				exp2[order[1]] += prob;
				exp3[order[2]] += prob;
			}

			Assert.That(p2, Is.EqualTo(exp2).Within(1e-6));
			Assert.That(p3, Is.EqualTo(exp3).Within(1e-6));
			Assert.That(new[] { p1.Sum(), p2.Sum(), p3.Sum() }, Is.All.EqualTo(1d).Within(1e-6));
		}

		[Test]
		public void AverageScoresAveragesEachRow()
		{
			Assert.That(RacePredictionExtension.AverageScores([[1, 10], [2, 20], [6, -60]]), Is.EqualTo(new[] { 3d, -10d }).Within(1e-12));
		}

		[Test]
		public void SoftmaxReturnsRatesPerRace()
		{
			double[] rates = [0.5, 0.3, 0.2, 0.9, 0.1];
			int[] races = [4, 4, 4, 7, 7];

			Assert.That(RacePredictionExtension.Softmax(rates.Select(x => Math.Log(x)).ToArray(), races), Is.EqualTo(rates).Within(1e-12));

			var large = RacePredictionExtension.Softmax([1000, 1001, -1000, 5000, 5000], races);
			Assert.That(large, Is.All.InRange(0d, 1d));
			Assert.That(new[] { large.Take(3).Sum(), large.Skip(3).Sum() }, Is.All.EqualTo(1d).Within(1e-12));
		}

		private static IEnumerable<int[]> Permutations(int[] items) => items.Length <= 1
			? new[] { items }
			: items.SelectMany(x => Permutations(items.Where(y => y != x).ToArray()).Select(rest => rest.Prepend(x).ToArray()));
	}
}
