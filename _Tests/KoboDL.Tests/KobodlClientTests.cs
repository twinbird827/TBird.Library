using KoboDL.Kobodl;
using NUnit.Framework;
using System;
using System.IO;

namespace KoboDL.Tests
{
	public class KobodlClientTests
	{
		[Test]
		public void ExePath_DiffersFromAppExeIgnoringCase()
		{
			var appExe = typeof(KobodlClient).Assembly.GetName().Name + ".exe";

			Assert.That(string.Equals(Path.GetFileName(new KobodlClient().ExePath), appExe, StringComparison.OrdinalIgnoreCase), Is.False);
		}
	}
}
