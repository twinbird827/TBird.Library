using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TBird.Core;
using TBird.DB.SQLite;
using TBird.Wpf;
using TBird.Wpf.Collections;
using TBird.Wpf.Controls;

namespace Netkeiba
{
	public partial class MainViewModel : MainViewModelBase
	{
		public MainViewModel()
		{
			_this = this;

			MessageService.SetService(new MainViewService());

			Logs = LogSource.ToBindableContextCollection();

			EYear = DateTime.Now.Year;
			SYear = EYear;

			S4RoundItems = S4RoundItemSources.ToBindableContextCollection();

			S4ResultItems = S4ResultItemSources.ToBindableContextCollection();

			S4Pairs = S4PairSources.ToBindableContextCollection();

			S4ResultEntries = S4ResultEntrySources.ToBindableContextCollection();

			S4Dates.AddOnPropertyChanged(this, async (sender, e) =>
			{
				if (string.IsNullOrWhiteSpace(S4Dates.SelectedItem?.Value)) return;

				var selection = ++_s4Selection;

				try
				{
					using var step4 = BeginStep4();

					var basyos = new Dictionary<string, string>()
					{
						{ "01", "札幌" },
						{ "02", "函館" },
						{ "03", "福島" },
						{ "04", "新潟" },
						{ "05", "東京" },
						{ "06", "中山" },
						{ "07", "中京" },
						{ "08", "京都" },
						{ "09", "阪神" },
						{ "10", "小倉" },
					};

					var date = MainViewModel.GetS4SelectedDate();
					S4RoundItemSources.Clear();

					// 用意は共有の集計を差し替えるので、重なると後に選んだ日付のボタンに先の日付の集計が残る
					using (await LockAsync())
					{
						if (selection != _s4Selection) return;

						var arr = await NetkeibaGetter.GetCurrentRaceIds(date);

						S4RoundHeader.TryDispose();
						S4RoundHeader = new UniformViewModel(arr.Select(x => x.Mid(4, 2)).Distinct().Select(x => new ComboboxItemModel(x, basyos[x])));

						string GetBasyoRound(string basyo, int i) => arr.FirstOrDefault(x => x.Mid(4, 2) == basyo && x.EndsWith(i.ToString(2))) ?? string.Empty;

						// 用意が終わる前にレースを押せると、モデルが無いまま、または前に選んだ日付のまま予想に入る
						using (var conn = AppUtil.CreateSQLiteControl())
						{
							await RacePrediction.InitializeAsync(conn, date);
						}
						// 用意している間に別の日付が選ばれたら、その日付の処理に任せる
						if (selection != _s4Selection) return;

						foreach (var i in Enumerable.Range(1, 12))
						{
							S4RoundItemSources.Add(new UniformViewModel<STEP4RoundItem>(S4RoundHeader.ColumnsSource
								.Select(x => GetBasyoRound(x.Value, i))
								.Select(x => new STEP4RoundItem(x))
							));
						}
					}
				}
				catch (Exception ex)
				{
					MessageService.Exception(ex);
					MessageService.Error(ex.Message);
				}
			});

			AppSetting.Instance.Save();
		}

		public ProgressViewModel Progress { get; } = new ProgressViewModel();

		private static MainViewModel? _this { get; set; }

		// 日付の選択の通し番号。日付の比較では、同じ日付を選び直した古い処理を見分けられない
		private int _s4Selection;

		// STEP4 の実行中の件数。STEP2 の実行中は -1
		private int _running;

		private readonly object _runningLock = new();

		public bool CanBeginStep2 => _running == 0;

		public bool CanBeginStep4 => 0 <= _running;

		/// <summary>STEP2 を始め、破棄すると終わる</summary>
		public IDisposable BeginStep2()
		{
			var step2 = Begin(() => CanBeginStep2, -1, "STEP2 か STEP4 の実行中なので、STEP2 を始められません。");

			// 残したボタンで予想すると STEP2 の集計を使う。選択も空にしないと、同じ日付を選び直しても通知されない
			WpfUtil.ExecuteOnUI(() =>
			{
				S4RoundItemSources.Clear();
				S4Dates.SelectedItem = null;
			});
			return step2;
		}

		/// <summary>STEP4 の用意か予想を始め、破棄すると終わる</summary>
		public static IDisposable BeginStep4() => _this!.Begin(() => _this.CanBeginStep4, 1, "STEP2 の実行中なので、STEP4 を始められません。");

		// 画面の Disable が効く前に続けて押せるので、判定と変更を 1 つの lock で行う。通知は UI スレッドを待つことがあるので lock の外で行う
		private IDisposable Begin(Func<bool> canBegin, int count, string error)
		{
			lock (_runningLock)
			{
				if (!canBegin()) throw new InvalidOperationException(error);
				_running += count;
			}
			NotifyRunning();

			return new Disposer<int>(count, x =>
			{
				lock (_runningLock)
				{
					_running -= x;
				}
				NotifyRunning();
			});
		}

		private void NotifyRunning()
		{
			OnPropertyChanged(nameof(CanBeginStep2));
			OnPropertyChanged(nameof(CanBeginStep4));
		}

		public static void AddLog(string message)
		{
			WpfUtil.ExecuteOnUI(() =>
			{
				if (_this == null) return;

				if (_logmax < _this.LogSource.Count)
				{
					_this.LogSource.RemoveAt(_logmax);
				}
				_this.LogSource.Insert(0, new ComboboxItemModel(DateTime.Now.ToString("yyyy/MM/dd HH:mm:ss.fff"), message));
			});
		}

		private const int _logmax = 1024;

		public IRelayCommand ClickSetting { get; } = STEPBase.CreateCommand(async _ =>
		{
			using (var conn = AppUtil.CreateSQLiteControl())
			{
				var date = DateTime.Now;
				var data = await conn.GetModelAsync(date.AddMonths(-6), date.AddDays(-4));
				var path = Path.Combine(Directories.DocumentsDirectory, $"{DateTime.Now.ToString("yyyyMMdd-HHmmss")}.csv");

				var properties = OptimizedHorseFeatures.GetProperties();
				using (var writer = new StreamWriter(path, false, Encoding.UTF8))
				{
					await writer.WriteLineAsync(properties.Select(x => x.Name).GetString(","));

					foreach (var x in data)
					{
						var line = properties.SelectInParallel(p => p.Property.GetValue(x).Str()).GetString(",");
						await writer.WriteLineAsync(line);
					}
				}
			}
		});

		public BindableCollection<ComboboxItemModel> LogSource { get; } = [];

		public BindableContextCollection<ComboboxItemModel> Logs { get; }

		public int SYear
		{
			get => _SYear;
			set => SetProperty(ref _SYear, value);
		}
		private int _SYear;

		public int EYear
		{
			get => _EYear;
			set => SetProperty(ref _EYear, value);
		}
		private int _EYear;

		public CheckboxItemModel S1Overwrite { get; } = new CheckboxItemModel("", "") { IsChecked = false };

		public IRelayCommand S1EXEC => new STEP1Command(this).CreateCommand();

		public CheckboxItemModel S2Overwrite { get; } = new CheckboxItemModel("", "") { IsChecked = false };

		public IRelayCommand S2EXEC => new STEP2Command(this).CreateCommand();

		public IRelayCommand S3EXEC => new STEP3Command(this).CreateCommand();

		public ComboboxViewModel S4Dates
		{
			get => _S4Dates;
			set => SetProperty(ref _S4Dates, value);
		}
		private ComboboxViewModel _S4Dates = new(Enumerable.Empty<ComboboxItemModel>());

		public IRelayCommand S4UPDATELIST => new STEP4UpdateListCommand(this).CreateCommand();

		public IRelayCommand S3EXECPREDICT => new STEP1OikiriCommad(this).CreateCommand();

		public IRelayCommand S1BIKOU => new STEP1BikouCommand(this).CreateCommand();

		public UniformViewModel S4RoundHeader
		{
			get => _S4RoundHeader;
			set => SetProperty(ref _S4RoundHeader, value);
		}
		private UniformViewModel _S4RoundHeader = new UniformViewModel(Enumerable.Empty<ComboboxItemModel>());

		public BindableCollection<UniformViewModel<STEP4RoundItem>> S4RoundItemSources { get; } = new BindableCollection<UniformViewModel<STEP4RoundItem>>();

		public BindableContextCollection<UniformViewModel<STEP4RoundItem>> S4RoundItems { get; }

		public BindableCollection<STEP4ResultItem> S4ResultItemSources { get; } = [];

		public BindableContextCollection<STEP4ResultItem> S4ResultItems { get; }

		public BindableCollection<PairPrediction> S4PairSources { get; } = [];

		public BindableContextCollection<PairPrediction> S4Pairs { get; }

		public BindableCollection<STEP4ResultEntry> S4ResultEntrySources { get; } = [];

		public BindableContextCollection<STEP4ResultEntry> S4ResultEntries { get; }

		public STEP4ResultEntry? S4ResultSelectedEntry
		{
			get => _S4ResultSelectedEntry;
			set
			{
				if (SetProperty(ref _S4ResultSelectedEntry, value) && value != null)
				{
					S4ResultItemSources.Clear();
					S4ResultItemSources.AddRange(value.Items);
					S4PairSources.Clear();
					S4PairSources.AddRange(value.Pairs);
				}
			}
		}
		private STEP4ResultEntry? _S4ResultSelectedEntry;

		public static void SetS4Result(STEP4ResultEntry entry)
		{
			if (_this == null) return;

			_this.S4ResultEntrySources.Add(entry);
			_this.S4ResultSelectedEntry = entry;
		}

		public static DateTime GetS4SelectedDate() => _this != null ? DateTime.ParseExact(_this.S4Dates.SelectedItem.Value, "yyyyMMdd", null) : DateTime.Now;

	}
}