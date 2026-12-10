using KoboDL.Kobodl;
using NUnit.Framework;
using System.Linq;
using System.Text.Json;

namespace KoboDL.Tests
{
	public class KobodlParserTests
	{
		private const string Email = "a@example.com";

		[Test]
		public void ParseUsers_HeaderOnly_ReturnsEmpty()
		{
			Assert.That(KobodlParser.ParseUsers("Email\tUserKey\tDeviceId\r\n"), Is.Empty);
		}

		[Test]
		public void ParseUsers_PaddedRowsWithMixedNewlines_ReturnsTrimmedEmails()
		{
			var stdout = "Email          \tUserKey\tDeviceId\r\na@example.com  \tk1     \td1\nbb@example.com \tk2     \td2\r\n\r\n";

			Assert.That(KobodlParser.ParseUsers(stdout), Is.EqualTo(new[] { "a@example.com", "bb@example.com" }));
		}

		[Test]
		public void ParseLibrary_ExcludesPreviewLockedMissingEntitlementAndSubscriptionOnly()
		{
			var json = """
				[
				  { "NewEntitlement": { "BookEntitlement": { "Accessibility": "Preview" }, "BookMetadata": { "Title": "preview" } } },
				  { "NewEntitlement": { "BookEntitlement": { "IsLocked": true }, "BookMetadata": { "Title": "locked" } } },
				  { "Other": {} },
				  { "NewEntitlement": { "BookSubscriptionEntitlement": { "Id": "x" } } },
				  { "NewEntitlement": { "BookEntitlement": { "Accessibility": "Full", "IsLocked": false }, "BookMetadata": { "Title": "ok", "RevisionId": "r1" } } }
				]
				""";

			var books = KobodlParser.ParseLibrary(json, Email);

			Assert.That(books, Has.Count.EqualTo(1));
			Assert.That(books[0].Title, Is.EqualTo("ok"));
			Assert.That(books[0].RevisionId, Is.EqualTo("r1"));
			Assert.That(books[0].Email, Is.EqualTo(Email));
		}

		[Test]
		public void ParseLibrary_AudiobookArchivedAndFinished_AreKeptWithFlags()
		{
			var json = """
				[
				  { "NewEntitlement": { "AudiobookEntitlement": { "IsRemoved": true }, "AudiobookMetadata": { "Title": "audio" } } },
				  { "NewEntitlement": { "BookEntitlement": { "IsRemoved": true }, "BookMetadata": { "Title": "archived" } } },
				  { "NewEntitlement": { "BookMetadata": { "Title": "read" }, "ReadingState": { "StatusInfo": { "Status": "Finished" } } } }
				]
				""";

			var books = KobodlParser.ParseLibrary(json, Email);

			Assert.That(books, Has.Count.EqualTo(3));
			Assert.That((books[0].IsAudiobook, books[0].IsArchived, books[0].IsRead), Is.EqualTo((true, true, false)));
			Assert.That((books[1].IsAudiobook, books[1].IsArchived, books[1].IsRead), Is.EqualTo((false, true, false)));
			Assert.That((books[2].IsAudiobook, books[2].IsArchived, books[2].IsRead), Is.EqualTo((false, false, true)));
		}

		[Test]
		public void ParseLibrary_Author_JoinsAuthorRolesOrFallsBackToFirstOrEmpty()
		{
			var json = """
				[
				  { "NewEntitlement": { "BookMetadata": { "Title": "t1", "ContributorRoles": [
				    { "Name": "Ill", "Role": "Illustrator" }, { "Name": "A1", "Role": "Author" }, { "Name": "A2", "Role": "Author" } ] } } },
				  { "NewEntitlement": { "BookMetadata": { "Title": "t2", "ContributorRoles": [ { "Name": "First" }, { "Name": "Second" } ] } } },
				  { "NewEntitlement": { "BookMetadata": { "Title": "t3" } } },
				  { "NewEntitlement": { "BookMetadata": { "Title": "t4", "ContributorRoles": [] } } }
				]
				""";

			var books = KobodlParser.ParseLibrary(json, Email);

			Assert.That(books.Select(x => x.Author), Is.EqualTo(new[] { "A1 & A2", "First", "", "" }));
		}

		[Test]
		public void ParseLibrary_RootNotArray_Throws()
		{
			Assert.Throws<JsonException>(() => KobodlParser.ParseLibrary("{}", Email));
		}

		[Test]
		public void ParseLibrary_Empty_Throws()
		{
			Assert.That(() => KobodlParser.ParseLibrary("", Email), Throws.InstanceOf<JsonException>());
		}

		[Test]
		public void BookItem_Status_JoinsInFixedOrder()
		{
			var book = new BookItem { Title = "", Author = "", Email = "", RevisionId = "", IsRead = true, IsArchived = true, IsAudiobook = true };
			var none = new BookItem { Title = "", Author = "", Email = "", RevisionId = "" };

			Assert.That(book.Status, Is.EqualTo("既読・アーカイブ・音声"));
			Assert.That(none.Status, Is.Empty);
		}
	}
}
