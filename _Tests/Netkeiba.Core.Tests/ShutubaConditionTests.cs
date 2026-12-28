using AngleSharp.Html.Parser;
using NUnit.Framework;

namespace Netkeiba.Core.Tests
{
	public class ShutubaConditionTests
	{
		[TestCase("<span class=\"Item03\"> 良</span>", "良")]
		[TestCase("<span class=\"Item03\"> 稍</span>", "稍重")]
		[TestCase("<span class=\"Item03\"> 不</span>", "不良")]
		// ダートはクラス名が違う
		[TestCase("<span class=\"Item04\"> 重</span>", "重")]
		[TestCase("<span class=\"Item04\"> 不</span>", "不良")]
		// 前の表記
		[TestCase("<span class=\"Item03\">/ 馬場:稍</span>", "稍重")]
		// 馬場状態の発表前
		[TestCase("", "")]
		public void ParseTrackConditionReturnsResultNotation(string item, string expected)
		{
			var doc = new HtmlParser().ParseDocument(
				$"<div class=\"RaceData01\">15:40発走 /<span> 芝2500m</span> 右&nbsp;A {item}<span class=\"Item05\">/ 直線：弱追風</span></div>");

			Assert.That(NetkeibaGetter.ParseTrackCondition(doc), Is.EqualTo(expected));
		}
	}
}
