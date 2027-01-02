using Netkeiba.Models;
using TBird.Core;

namespace Netkeiba.Scheduler
{
	public static class RaceDayJob
	{
		public static async Task<int> RunAsync()
		{
			var today = DateTime.Today;
			var schedules = (await NetkeibaGetter.GetRaceSchedules(today)).OrderBy(x => x.StartTime).ToArray();
			if (!schedules.Any())
			{
				MessageService.Debug("非開催日のため終了します。");
				return 0;
			}

			await InitializeAsync(today);

			// 取得は数秒で終わるので、同じ時刻なら予想より先にする
			var actions = schedules
				.SelectMany(s => ValueMarket.Points.Append(RaceOdds.Now).Select(m => (s.RaceId, s.StartTime, Minutes: m, At: s.StartTime.AddMinutes(-m))))
				.OrderBy(x => x.At)
				.ThenBy(x => x.Minutes == RaceOdds.Now);
			foreach (var x in actions)
			{
				await WaitUntilAsync(x.At);

				if (x.Minutes == RaceOdds.Now)
				{
					if (x.StartTime <= DateTime.Now) continue;
					await TryAsync(x.RaceId, () => SendRaceAsync(x.RaceId, x.StartTime));
				}
				else if (DateTime.Now <= x.At + MaxPointDelay)
				{
					await TryAsync(x.RaceId, () => SaveOddsPointAsync(x.RaceId, x.Minutes));
				}
				else
				{
					MessageService.Debug($"ﾚｰｽID：{x.RaceId} の {x.Minutes} 分前のオッズは、時刻を過ぎたため取得しません。");
				}
			}

			return 0;
		}

		// これより遅れて取ると、別の時点のオッズがその時点の値として残る
		private static readonly TimeSpan MaxPointDelay = TimeSpan.FromMinutes(2);

		private static async Task SaveOddsPointAsync(string raceid, int minutes)
		{
			var win = await NetkeibaGetter.GetOdds(raceid, 1);
			var place = await NetkeibaGetter.GetOdds(raceid, 2);
			var acquired = DateTime.Now;

			// WPF の予想が DB を長く書き込み中にすることがあるので、書き込みだけ順番を待つ
			using (await RacePrediction.LockPredictAsync())
			using (var conn = AppUtil.CreateSQLiteControl())
			{
				await conn.InsertOddsPointAsync(raceid, minutes, 1, win, acquired);
				await conn.InsertOddsPointAsync(raceid, minutes, 2, place, acquired);
			}
			if (win.Count == 0 || place.Count == 0) throw new InvalidOperationException($"{minutes} 分前の単勝か複勝のオッズが取得できません。");
		}

		public static async Task<int> PredictAsync(string[] raceids)
		{
			var today = DateTime.Today;
			var schedules = await NetkeibaGetter.GetRaceSchedules(today);

			await InitializeAsync(today);

			foreach (var raceid in raceids)
			{
				var start = schedules.Where(x => x.RaceId == raceid).Select(x => (DateTime?)x.StartTime).FirstOrDefault();
				await TryAsync(raceid, () => SendRaceAsync(raceid, start));
			}
			return 0;
		}

		private static async Task InitializeAsync(DateTime today)
		{
			using (var conn = AppUtil.CreateSQLiteControl())
			{
				await RacePrediction.InitializeAsync(conn, today);
			}
		}

		private static async Task SendRaceAsync(string raceid, DateTime? start)
		{
			var (predictions, pairs) = await RacePrediction.PredictShutsubaAsync(raceid);
			if (!predictions.Any()) throw new InvalidOperationException("出馬表が取得できません。");
			var image = RaceTableImage.Create(predictions, pairs, start);
			await DiscordWebhook.SendAsync(image.Header, ($"{raceid}.png", image.Png));
		}

		// 1 件の失敗で残りのレースを止めない
		private static async Task TryAsync(string target, Func<Task> action)
		{
			try
			{
				await action();
			}
			catch (Exception ex)
			{
				MessageService.Exception(ex);
				try
				{
					await DiscordWebhook.SendAsync($"{target} が失敗しました: {ex.Message}");
				}
				catch (Exception ex2)
				{
					MessageService.Exception(ex2);
				}
			}
		}

		// 長い 1 回の Task.Delay はスリープ復帰後に予定時刻を過ぎても発火しないため、1 分以下ずつ時刻を見直す
		private static async Task WaitUntilAsync(DateTime at)
		{
			for (var rest = at - DateTime.Now; TimeSpan.Zero < rest; rest = at - DateTime.Now)
			{
				await Task.Delay(rest < TimeSpan.FromMinutes(1) ? rest : TimeSpan.FromMinutes(1));
			}
		}
	}
}
