using System.Linq;
using System.Text.Json;
using Netkeiba.Models;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class ValueModelTests
	{
		[Test]
		public void ParseReadsAllModels()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueModel { Models = ["a", "b", "c"], Columns = ValueHistory.Columns, PairModels = ["d", "e", "f"], PairDrift = "g", PairColumns = ValuePair.Columns });

			var model = ValueModel.Parse(json);

			Assert.That(model.Models, Is.EqualTo(new[] { "a", "b", "c" }));
			Assert.That(model.PairModels, Is.EqualTo(new[] { "d", "e", "f" }));
			Assert.That(model.PairDrift, Is.EqualTo("g"));
		}

		[Test]
		public void ParseRejectsFormatWithoutPairModels()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new { Models = new[] { "a", "b", "c" }, Drift = "d", ValueHistory.Columns });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}

		[Test]
		public void ParseRejectsDifferentPairColumns()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueModel { Models = ["a"], Columns = ValueHistory.Columns, PairModels = ["d"], PairColumns = ValuePair.Columns.SkipLast(1).ToArray() });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}

		[Test]
		public void ParseRejectsSingleModelFormat()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new { Model = "a", Drift = "d", ValueHistory.Columns, PairModels = new[] { "e" }, PairColumns = ValuePair.Columns });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}

		[Test]
		public void ParseRejectsDifferentColumns()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueModel { Models = ["a", "b", "c"], Columns = ValueHistory.Columns.SkipLast(1).ToArray(), PairModels = ["d"], PairColumns = ValuePair.Columns });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}
	}
}
