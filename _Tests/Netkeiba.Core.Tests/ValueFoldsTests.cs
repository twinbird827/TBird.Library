using System.Linq;
using System.Text.Json;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class ValueFoldsTests
	{
		[TestCase(false, "p", 1)]
		[TestCase(true, "p", 0)]
		[TestCase(false, "q", 0)]
		public void ModelsAreKeptOnlyForSameColumnsAndParameters(bool isOtherColumns, string parameters, int years)
		{
			var columns = isOtherColumns ? ValueHistory.Columns.Reverse().ToArray() : ValueHistory.Columns;
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueFolds { Columns = columns, Parameters = "p", Years = { [2016] = new(["a", "b", "c"], "d") } });

			var folds = ValueFolds.Parse(json, parameters);

			Assert.That(folds.Years, Has.Count.EqualTo(years));
			Assert.That(folds.Columns, Is.EqualTo(ValueHistory.Columns));
			Assert.That(folds.Parameters, Is.EqualTo(parameters));
			if (0 < years)
			{
				Assert.That(folds.Years[2016].Models, Is.EqualTo(new[] { "a", "b", "c" }));
				Assert.That(folds.Years[2016].Drift, Is.EqualTo("d"));
			}
		}
	}
}
