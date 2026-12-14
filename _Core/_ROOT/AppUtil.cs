using AngleSharp;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Io;
using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using TBird.Core;
using TBird.DB;
using TBird.DB.SQLite;
using TBird.Web;

namespace Netkeiba
{
	public static class AppUtil
	{
		public static string Sqlitepath { get; } = PathSetting.GetPath(@"database", "database.sqlite3");

		public static SQLiteControl CreateSQLiteControl() => new SQLiteControl(Sqlitepath, string.Empty, false, false, 1024 * 1024, true);

		public static async Task<IHtmlDocument> GetDocument(bool login, string url)
		{
			if (_loginsession.AddMinutes(10) < DateTime.Now)
			{
				if (_logincontext != null) _logincontext.Dispose();
				_logincontext = null;
				if (_guestcontext != null) _guestcontext.Dispose();
				_guestcontext = null;
				_loginsession = DateTime.Now;
			}

			var config = Configuration.Default.WithDefaultLoader().WithJs().WithDefaultCookies();

			if (login)
			{
				if (_logincontext == null)
				{
					var logincontext = BrowsingContext.New(config);

					await LoginAsync(logincontext);

					// 送信完了前に代入すると、失敗時に未ログインの context が以後の login 経路で使い回される
					_logincontext = logincontext;
				}
			}
			else
			{
				if (_guestcontext == null)
				{
					_guestcontext = BrowsingContext.New(config);
				}
			}

			var context = login ? _logincontext : _guestcontext;

			if (context == null) throw new ApplicationException("");

			using (await _lock.LockAsync())
			{
				await Task.Delay(1250);

				MessageService.Debug($"req: {url}");

				return await context.OpenAsync(url).RunAsync(x => ((x.DocumentElement as IHtmlDocument) ?? x as IHtmlDocument).NotNull());
			}
		}

		/// <summary>ﾛｸﾞｲﾝﾍﾟｰｼﾞの JS と同じ手順で SP の API へ認証し、PC 側のﾛｸﾞｲﾝ完了ﾍﾟｰｼﾞでﾛｸﾞｲﾝできたかを確かめる</summary>
		/// <remarks>ﾛｸﾞｲﾝﾌｫｰﾑは JS が CSRF ﾄｰｸﾝ付きで API へ送る作りで、ﾌｫｰﾑを直接送信してもﾛｸﾞｲﾝできない</remarks>
		private static async Task LoginAsync(IBrowsingContext context)
		{
			var csrf = await CallLoginApiAsync(context, "pid=api_get_two_factor_csrf", null);
			if (!csrf.TryGetProperty("csrf_token", out var token)) throw new InvalidOperationException($"netkeibaのCSRFﾄｰｸﾝを取得できません。{csrf}");

			var result = await CallLoginApiAsync(context, "pid=api_web_login&action=auth", new Dictionary<string, string>
			{
				["login_id"] = AppSetting.Instance.NetkeibaId,
				["pswd"] = AppSetting.Instance.NetkeibaPassword,
				["csrf_token"] = token.GetString() ?? string.Empty,
			});

			var done = await context.OpenAsync(new Url(new Url("https://regist.netkeiba.com/account/"), GetLoginRedirectUrl(result)));

			// ﾍｯﾀﾞのｱｶｳﾝﾄﾒﾆｭｰはﾛｸﾞｲﾝ済みでだけ出る（未ﾛｸﾞｲﾝでは Icon_Login に置き換わる）
			if (done.QuerySelector("a.Icon_Account") == null)
			{
				throw new InvalidOperationException($"netkeibaにﾛｸﾞｲﾝできません。ﾛｸﾞｲﾝ完了ﾍﾟｰｼﾞにｱｶｳﾝﾄﾒﾆｭｰがありません。{done.Url}");
			}
		}

		/// <summary>ﾛｸﾞｲﾝ API の応答からﾛｸﾞｲﾝ完了ﾍﾟｰｼﾞの相対 URL を取り出す。ﾛｸﾞｲﾝできない応答なら例外</summary>
		public static string GetLoginRedirectUrl(JsonElement result)
		{
			if (result.TryGetProperty("two_factor_required", out var tfa) && (tfa.ValueKind == JsonValueKind.True || tfa.ToString() == "1"))
			{
				throw new InvalidOperationException("netkeibaのﾛｸﾞｲﾝに二要素認証(SMS)を求められました。自動ﾛｸﾞｲﾝできません。");
			}
			if (!result.TryGetProperty("redirect_url", out var redirect) || redirect.ValueKind != JsonValueKind.String)
			{
				var message = result.TryGetProperty("message", out var m) ? m.ToString() : result.ToString();
				throw new InvalidOperationException($"netkeibaにﾛｸﾞｲﾝできません。{message}");
			}
			return redirect.GetString().NotNull();
		}

		private static async Task<JsonElement> CallLoginApiAsync(IBrowsingContext context, string query, Dictionary<string, string>? fields)
		{
			var url = new Url($"https://regist.sp.netkeiba.com/?{query}&output=json");
			var request = fields == null ? DocumentRequest.Get(url) : DocumentRequest.PostAsUrlencoded(url, fields);
			// Origin・Referer が無いと CSRF 検証で「画面の有効性を確認できませんでした」と弾かれる
			request.Headers["X-Requested-With"] = "XMLHttpRequest";
			request.Headers["Origin"] = "https://regist.netkeiba.com";
			request.Referer = "https://regist.netkeiba.com/account/?pid=login";
			var document = await context.OpenAsync(request);
			return JsonDocument.Parse(document.DocumentElement?.TextContent ?? string.Empty).RootElement;
		}

		private static int _pararell = 1;

		/// <summary>多重起動抑止ﾛｯｸ</summary>
		private static Locker _lock = Locker.Create(_pararell);

		private static IBrowsingContext? _logincontext;
		private static DateTime _loginsession = DateTime.Now.AddDays(-1);
		private static IBrowsingContext? _guestcontext;

	}
}