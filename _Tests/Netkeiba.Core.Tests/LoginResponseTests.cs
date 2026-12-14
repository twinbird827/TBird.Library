using Netkeiba;
using NUnit.Framework;
using System;
using System.Text.Json;

namespace Netkeiba.Core.Tests
{
	public class LoginResponseTests
	{
		[Test]
		public void TwoFactorRequiredThrows()
		{
			var json = JsonDocument.Parse("{\"two_factor_required\":true,\"redirect_url\":\"?pid=login_after\"}").RootElement;

			var ex = Assert.Throws<InvalidOperationException>(() => AppUtil.GetLoginRedirectUrl(json));
			Assert.That(ex!.Message, Does.Contain("二要素認証"));
		}

		[Test]
		public void MissingRedirectThrowsWithMessage()
		{
			var json = JsonDocument.Parse("{\"message\":\"ID or password is wrong\"}").RootElement;

			var ex = Assert.Throws<InvalidOperationException>(() => AppUtil.GetLoginRedirectUrl(json));
			Assert.That(ex!.Message, Does.Contain("ID or password is wrong"));
		}

		[Test]
		public void RedirectUrlIsReturned()
		{
			var json = JsonDocument.Parse("{\"redirect_url\":\"?pid=login_after\"}").RootElement;

			Assert.That(AppUtil.GetLoginRedirectUrl(json), Is.EqualTo("?pid=login_after"));
		}
	}
}
