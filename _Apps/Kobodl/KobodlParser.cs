using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace KoboDL.Kobodl
{
	/// <summary>kobodl の出力を解析する（I/O なし）。</summary>
	public static class KobodlParser
	{
		/// <summary><c>kobodl --fmt tsv user list</c> の stdout から Email 一覧を取り出す。</summary>
		/// <remarks>tabulate の tsv は各列を空白で埋めるため Trim する。</remarks>
		public static IReadOnlyList<string> ParseUsers(string stdout) => stdout
			.Split('\n')
			.Skip(1)
			.Select(line => line.Split('\t')[0].Trim())
			.Where(email => email != "")
			.ToList();

		/// <summary><c>--export-library</c> の JSON 配列を蔵書一覧へ変換する。</summary>
		/// <remarks>
		/// 除外条件は kobodl actions.py の __GetBookList と同じ（既読は除外しない）。
		/// プロパティ欠落・型違いは「無い」扱いにし、ルートが配列でないときだけ <see cref="JsonException"/> を投げる。
		/// </remarks>
		public static IReadOnlyList<BookItem> ParseLibrary(string json, string email)
		{
			using var doc = JsonDocument.Parse(json);
			if (doc.RootElement.ValueKind != JsonValueKind.Array)
			{
				throw new JsonException($"export のルートが配列ではありません: {doc.RootElement.ValueKind}");
			}

			var books = new List<BookItem>();
			foreach (var item in doc.RootElement.EnumerateArray())
			{
				if (Obj(item, "NewEntitlement") is not { } ent) continue;

				var bookEnt = Obj(ent, "BookEntitlement");
				if (Str(bookEnt, "Accessibility") == "Preview" || True(bookEnt, "IsLocked")) continue;

				var isAudiobook = false;
				if (Obj(ent, "BookMetadata") is not { } meta)
				{
					if (Obj(ent, "AudiobookMetadata") is not { } audio) continue;
					meta = audio;
					isAudiobook = true;
				}

				books.Add(new BookItem
				{
					Title = Str(meta, "Title") ?? "",
					Author = GetAuthor(meta),
					Email = email,
					RevisionId = Str(meta, "RevisionId") ?? "",
					IsRead = Str(Obj(Obj(ent, "ReadingState"), "StatusInfo"), "Status") == "Finished",
					IsArchived = True(bookEnt, "IsRemoved") || True(Obj(ent, "AudiobookEntitlement"), "IsRemoved"),
					IsAudiobook = isAudiobook,
				});
			}
			return books;
		}

		private static string GetAuthor(JsonElement meta)
		{
			if (Prop(meta, "ContributorRoles") is not { ValueKind: JsonValueKind.Array } roles) return "";

			var all = roles.EnumerateArray().ToList();
			var authors = all.Where(x => Str(x, "Role") == "Author").Select(x => Str(x, "Name")).OfType<string>().ToList();
			return authors.Count > 0
				? string.Join(" & ", authors)
				: all.Count > 0 ? Str(all[0], "Name") ?? "" : "";
		}

		private static JsonElement? Prop(JsonElement? e, string name) =>
			e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

		private static JsonElement? Obj(JsonElement? e, string name) =>
			Prop(e, name) is { ValueKind: JsonValueKind.Object } v ? v : null;

		private static string? Str(JsonElement? e, string name) =>
			Prop(e, name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

		private static bool True(JsonElement? e, string name) =>
			Prop(e, name)?.ValueKind == JsonValueKind.True;
	}
}
