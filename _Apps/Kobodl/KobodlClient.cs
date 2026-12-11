using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TBird.Core;

namespace KoboDL.Kobodl
{
	/// <summary>kobodl-windows.exe の取得と各コマンドの実行。</summary>
	/// <remarks>呼び出しは同時に 1 つだけにすること（トークン更新で kobodl.json を書き直すため並列だと競合する）。</remarks>
	public class KobodlClient
	{
		public const string DownloadUrl = "https://github.com/subdavis/kobo-book-downloader/releases/latest/download/kobodl-windows.exe";

		/// <summary>kobodl 1 実行あたりの上限（user add を除く）。</summary>
		public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(120);

		// kobodl.exe にすると Windows では大文字小文字違いの KoboDL.exe と同じファイルになり、自分自身を起動し続ける
		public string ExePath { get; } = Path.Combine(AppContext.BaseDirectory, "kobodl-windows.exe");

		/// <summary>kobodl-windows.exe が無ければ GitHub から取得する。失敗時は例外。</summary>
		public async Task EnsureExeAsync()
		{
			if (File.Exists(ExePath)) return;

			var tmp = ExePath + ".download";
			try
			{
				using (var http = new HttpClient())
				using (var res = await http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
				{
					res.EnsureSuccessStatusCode();
					await using var file = File.Create(tmp);
					await res.Content.CopyToAsync(file);
					if (file.Length == 0) throw new InvalidDataException("取得したファイルが空です");
				}
				File.Move(tmp, ExePath, overwrite: true);
			}
			catch
			{
				File.Delete(tmp);
				throw;
			}
		}

		/// <summary>登録済みユーザーの Email 一覧。失敗時はエラー表示のうえ空を返す。</summary>
		public async Task<IReadOnlyList<string>> GetUsersAsync()
		{
			string[] args = ["--fmt", "tsv", "user", "list"];
			try
			{
				var r = await RunAsync(args);
				if (r.ExitCode == 0) return KobodlParser.ParseUsers(r.StdOut);
				Log(args, r, null);
			}
			catch (Exception ex) when (ex is TimeoutException or Win32Exception)
			{
				Log(args, null, ex);
			}
			MessageService.Error("ユーザー一覧の取得に失敗しました");
			return [];
		}

		/// <summary>コンソール窓で <c>kobodl user add</c> を起動し、窓が閉じるまで待つ。</summary>
		/// <remarks>認証はユーザーがブラウザで行うためタイムアウトを設けず、終了コードも見ない（結果は再取得に現れる）。</remarks>
		public Task AddUserAsync() => CoreUtil.ExecuteAsync(new ProcessStartInfo(ExePath)
		{
			Arguments = "user add",
			UseShellExecute = true,
			WorkingDirectory = AppContext.BaseDirectory,
		}, null);

		/// <summary>ユーザーを削除し、成否を返す。</summary>
		/// <remarks>kobodl は該当なしでも終了コード 0 で "No user with ..." を出すため stdout で判定する。</remarks>
		public async Task<bool> RemoveUserAsync(string email)
		{
			string[] args = ["user", "rm", email];
			try
			{
				var r = await RunAsync(args);
				if (r.ExitCode == 0 && r.StdOut.TrimStart().StartsWith("Removed ", StringComparison.Ordinal)) return true;
				Log(args, r, null);
			}
			catch (Exception ex) when (ex is TimeoutException or Win32Exception)
			{
				Log(args, null, ex);
			}
			return false;
		}

		public async Task<bool> GetBookAsync(string id, string path)
		{
			string[] args = ["book", "get", id, "--output-dir", path];
			try
			{
				var r = await RunAsync(args);
				if (r.ExitCode == 0 && r.StdErr.TrimStart().StartsWith("Downloading", StringComparison.Ordinal)) return true;
				Log(args, r, null);
			}
			catch (Exception ex) when (ex is TimeoutException or Win32Exception)
			{
				Log(args, null, ex);
			}
			return false;
		}

		/// <summary>ユーザーの蔵書一覧。失敗時はログのうえ例外を投げる。</summary>
		/// <remarks>
		/// 表出力は cp932 外の文字（Archived の絵文字等）で kobodl が落ちるため読まず、先に書き終わる export JSON を使う。
		/// 同じ理由で終了コードは成否に使わない。
		/// </remarks>
		public async Task<IReadOnlyList<BookItem>> GetBooksAsync(string email)
		{
			var path = Path.GetTempFileName();
			string[] args = ["book", "list", "--user", email, "--export-library", path];
			KobodlResult? r = null;
			try
			{
				r = await RunAsync(args);
				return KobodlParser.ParseLibrary(File.ReadAllText(path), email);
			}
			catch (Exception ex)
			{
				Log(args, r, ex);
				throw;
			}
			finally
			{
				File.Delete(path);
			}
		}

		/// <remarks>
		/// CoreUtil.ExecuteAsync は stderr を読み捨てるため使わない。
		/// stdout / stderr は片方だけ読むとパイプ満杯で止まるので、両方の読み取りを始めてから終了を待つ。
		/// PyInstaller の onefile exe は子プロセスを作るため、タイムアウト時はツリーごと終了する。
		/// </remarks>
		private async Task<KobodlResult> RunAsync(params string[] args)
		{
			var encoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage);
			var info = new ProcessStartInfo(ExePath)
			{
				WorkingDirectory = AppContext.BaseDirectory,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
				StandardOutputEncoding = encoding,
				StandardErrorEncoding = encoding,
			};
			foreach (var arg in args) info.ArgumentList.Add(arg);

			using var process = Process.Start(info) ?? throw new InvalidOperationException("kobodl を起動できませんでした");
			var stdout = process.StandardOutput.ReadToEndAsync();
			var stderr = process.StandardError.ReadToEndAsync();

			using var cts = new CancellationTokenSource(Timeout);
			try
			{
				await process.WaitForExitAsync(cts.Token);
			}
			catch (OperationCanceledException)
			{
				process.Kill(entireProcessTree: true);
				throw new TimeoutException($"kobodl {string.Join(" ", args)} が {Timeout.TotalSeconds:0} 秒で終わりませんでした");
			}
			return new KobodlResult(process.ExitCode, await stdout, await stderr);
		}

		private static void Log(string[] args, KobodlResult? r, Exception? ex)
		{
			MessageService.AppendLogfile($"kobodl {string.Join(" ", args)} failed: ExitCode={r?.ExitCode.ToString() ?? "-"}{Environment.NewLine}{ex}{Environment.NewLine}stderr:{Environment.NewLine}{r?.StdErr}");
		}
	}
}
