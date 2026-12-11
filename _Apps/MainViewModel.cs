using KoboDL.Kobodl;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using TBird.Core;
using TBird.Wpf;
using TBird.Wpf.Collections;
using TBird.Wpf.Controls;

namespace KoboDL
{
	public class MainViewModel : MainViewModelBase
	{
		/// <summary>ユーザー絞り込みで条件なしを表す項目。</summary>
		public const string AllUsers = "全員";

		private readonly KobodlClient _client = new();

		public MainViewModel()
		{
			// 画面へ変更を届けるのは BindableContextCollection だけなので末尾で包む
			FilteredBooks = Books
				.ToBindableWhereCollection(Match)
				.AddOnRefreshCollection(this, nameof(TitleFilter), nameof(AuthorFilter), nameof(UserFilter))
				.ToBindableSortedCollection(x => x.Title, false)
				.ToBindableContextCollection();
			AddCollectionChanged(FilteredBooks, (_, _) => FilteredCount = FilteredBooks.Count);

			AddUserCommand = RelayCommand.Create(_ => AddUserAsync());
			DeleteUserCommand = RelayCommand.Create(_ => DeleteUserAsync(), _ => SelectedUser != null)
				.AddCanExecuteChanged(this, nameof(SelectedUser));
			GetBookCommand = RelayCommand.Create(_ => GetBookAsync(), _ => SelectedBook != null)
				.AddCanExecuteChanged(this, nameof(SelectedBook));

			Loaded.Add(async () =>
			{
				if (await EnsureExeAsync()) await RefreshAsync();
			});
		}

		public ICommand AddUserCommand { get; }

		public ICommand DeleteUserCommand { get; }

		public ICommand GetBookCommand { get; }

		public IReadOnlyList<string> Users
		{
			get => _Users;
			private set => SetProperty(ref _Users, value);
		}
		private IReadOnlyList<string> _Users = [];

		public string? SelectedUser
		{
			get => _SelectedUser;
			set => SetProperty(ref _SelectedUser, value);
		}
		private string? _SelectedUser;

		public bool IsUserEmpty
		{
			get => _IsUserEmpty;
			private set => SetProperty(ref _IsUserEmpty, value);
		}
		private bool _IsUserEmpty;

		public BindableCollection<BookItem> Books { get; } = new();

		public BindableContextCollection<BookItem> FilteredBooks { get; }

		public BookItem? SelectedBook
		{
			get => _SelectedBook;
			set => SetProperty(ref _SelectedBook, value);
		}
		private BookItem? _SelectedBook = null;

		public string TitleFilter
		{
			get => _TitleFilter;
			set => SetProperty(ref _TitleFilter, value ?? "");
		}
		private string _TitleFilter = "";

		public string AuthorFilter
		{
			get => _AuthorFilter;
			set => SetProperty(ref _AuthorFilter, value ?? "");
		}
		private string _AuthorFilter = "";

		public IReadOnlyList<string> AuthorCandidates
		{
			get => _AuthorCandidates;
			private set => SetProperty(ref _AuthorCandidates, value);
		}
		private IReadOnlyList<string> _AuthorCandidates = [];

		public IReadOnlyList<string> UserFilterItems
		{
			get => _UserFilterItems;
			private set => SetProperty(ref _UserFilterItems, value);
		}
		private IReadOnlyList<string> _UserFilterItems = [AllUsers];

		/// <remarks>ItemsSource 差し替え中に ComboBox が null を書き戻すことがあるため string? で受ける。</remarks>
		public string? UserFilter
		{
			get => _UserFilter;
			set => SetProperty(ref _UserFilter, value);
		}
		private string? _UserFilter = AllUsers;

		public int TotalCount
		{
			get => _TotalCount;
			private set => SetProperty(ref _TotalCount, value);
		}
		private int _TotalCount;

		public int FilteredCount
		{
			get => _FilteredCount;
			private set => SetProperty(ref _FilteredCount, value);
		}
		private int _FilteredCount;

		private bool Match(BookItem x) =>
			(TitleFilter == "" || x.Title.Contains(TitleFilter, StringComparison.OrdinalIgnoreCase)) &&
			(AuthorFilter == "" || x.Author.Contains(AuthorFilter, StringComparison.OrdinalIgnoreCase)) &&
			(UserFilter == AllUsers || x.Email == UserFilter);

		private async Task<bool> EnsureExeAsync()
		{
			try
			{
				await _client.EnsureExeAsync();
				return true;
			}
			catch (Exception ex)
			{
				MessageService.Exception(ex);
				MessageService.Error($"kobodl の取得に失敗しました: {ex.Message}");
				WpfUtil.ExecuteOnUI(() => Application.Current.Shutdown());
				return false;
			}
		}

		private async Task AddUserAsync()
		{
			ShowProgress = true;
			try
			{
				await _client.AddUserAsync();
				await RefreshAsync();
			}
			catch (Win32Exception ex)
			{
				MessageService.Exception(ex);
				// WpfMessageService.Exception はログだけでダイアログを出さない
				MessageService.Error($"kobodl を起動できませんでした: {ex.Message}");
			}
			finally
			{
				ShowProgress = false;
			}
		}

		private async Task DeleteUserAsync()
		{
			if (SelectedUser is not { } email || !MessageService.Confirm($"{email} を削除しますか？")) return;

			ShowProgress = true;
			try
			{
				if (!await _client.RemoveUserAsync(email))
				{
					MessageService.Error($"{email} の削除に失敗しました");
				}
				await RefreshAsync();
			}
			finally
			{
				ShowProgress = false;
			}
		}

		/// <summary>ユーザー一覧と全ユーザーの蔵書を取り直す。</summary>
		/// <remarks>kobodl.json の書き込み競合を避けるためユーザー間も逐次に実行する。</remarks>
		private async Task RefreshAsync()
		{
			var users = await _client.GetUsersAsync();

			var books = new List<BookItem>();
			var failed = new List<string>();
			foreach (var email in users)
			{
				try
				{
					books.AddRange(await _client.GetBooksAsync(email));
				}
				catch (Exception)
				{
					// 詳細は GetBooksAsync がログへ書いている
					failed.Add(email);
				}
			}

			// Loaded はバックグラウンドで走る。ComboBox の ItemsSource 差し替えが選択値へ null を書き戻すため、
			// UI スレッドで同期的に差し替えてから選択値を戻す
			WpfUtil.ExecuteOnUI(() =>
			{
				var selected = SelectedUser;
				var filter = UserFilter;

				Users = users;
				SelectedUser = selected != null && users.Contains(selected) ? selected : users.FirstOrDefault();
				IsUserEmpty = users.Count == 0;

				UserFilterItems = [AllUsers, .. users];
				UserFilter = filter != null && users.Contains(filter) ? filter : AllUsers;

				Books.Clear();
				Books.AddRange(books);
				TotalCount = Books.Count;

				AuthorCandidates = books
					.SelectMany(x => x.Author.Split(" & "))
					.Select(x => x.Trim())
					.Where(x => x != "")
					.Distinct()
					.Order(StringComparer.CurrentCulture)
					.ToList();
			});

			if (failed.Count > 0)
			{
				MessageService.Error("次のユーザーの蔵書取得に失敗しました:\n" + string.Join("\n", failed));
			}
		}

		private async Task GetBookAsync()
		{
			if (SelectedBook == null) return;

			var path = WpfDialog.ShowSelectedFolder(Directories.DownloadDirectory);

			if (string.IsNullOrEmpty(path)) return;

			if (await _client.GetBookAsync(SelectedBook.RevisionId, path))
			{
				MessageService.Info("ダウンロードが成功しました。");
			}
			else
			{
				MessageService.Error("ダウンロードが失敗しました。ログを確認してください。");
			}
		}
	}
}
