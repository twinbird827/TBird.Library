using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class SeriPriceTests
	{
		[TestCase("6億2,640万円<span class=\"seri_name\"> (2017年 セレクトセール)</span>", 626400000)]
		[TestCase("1億円<span class=\"seri_name\"> (2017年 セレクトセール)</span>", 100000000)]
		[TestCase("2,640万円<span class=\"seri_name\"> (2017年 セレクトセール)</span>", 26400000)]
		[TestCase("-", 0)]
		public void CalculateSeriReadsYen(string html, long expected)
		{
			Assert.That(NetkeibaGetter.CalculateSeri(html), Is.EqualTo(expected));
		}
	}
}
