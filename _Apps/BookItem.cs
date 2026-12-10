using System.Linq;
using TBird.Wpf;

namespace KoboDL
{
	/// <summary>蔵書一覧の 1 行。</summary>
	/// <remarks>BindableWhereCollection が IBindable を要求するため BindableBase を継承する。</remarks>
	public class BookItem : BindableBase
	{
		public required string Title { get; init; }

		public required string Author { get; init; }

		public required string Email { get; init; }

		public required string RevisionId { get; init; }

		public bool IsRead { get; init; }

		public bool IsArchived { get; init; }

		public bool IsAudiobook { get; init; }

		/// <summary>既読・アーカイブ・音声のうち true のものをこの順に「・」で連結した文字列。</summary>
		public string Status => string.Join("・", new[] { (IsRead, "既読"), (IsArchived, "アーカイブ"), (IsAudiobook, "音声") }
			.Where(x => x.Item1)
			.Select(x => x.Item2));
	}
}
