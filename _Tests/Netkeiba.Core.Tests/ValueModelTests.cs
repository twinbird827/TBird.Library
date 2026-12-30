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
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueModel { Models = ["a", "b", "c"], Columns = ValueHistory.Columns });

			Assert.That(ValueModel.Parse(json).Models, Is.EqualTo(new[] { "a", "b", "c" }));
		}

		[Test]
		public void ParseRejectsSingleModelFormat()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new { Model = "a", Drift = "d", ValueHistory.Columns });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}

		[Test]
		public void ParseRejectsDifferentColumns()
		{
			var json = JsonSerializer.SerializeToUtf8Bytes(new ValueModel { Models = ["a", "b", "c"], Columns = ValueHistory.Columns.SkipLast(1).ToArray() });

			Assert.That(() => ValueModel.Parse(json), Throws.InvalidOperationException.With.Message.Contains("STEP3 をやり直してください"));
		}
	}
}
