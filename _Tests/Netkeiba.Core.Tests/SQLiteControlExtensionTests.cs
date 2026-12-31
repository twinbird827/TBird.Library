using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Netkeiba.Models;
using NUnit.Framework;
using TBird.DB;
using TBird.DB.SQLite;

namespace Netkeiba.Core.Tests
{
	public class SQLiteControlExtensionTests
	{
		[Test]
		public async Task RemoveShortageMissingDatasKeepsOnlyConfirmedRaces()
		{
			using (var conn = CreateDatabase("remove-shortage"))
			{
				await conn.CreateOrig();
				await conn.CreateOikiri();

				foreach (var (raceid, date, rank) in new[] { ("old", "2024/01/06", "1"), ("new", "2024/01/13", "0") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID, 開催日) VALUES ('{raceid}', '{date}')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 着順) VALUES ('{raceid}', '1', '{rank}')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_oikiri (ﾚｰｽID, 馬ID) VALUES ('{raceid}', 'h1')");
				}

				await conn.RemoveShortageMissingDatasAsync();

				foreach (var table in new[] { "t_orig_h", "t_orig_d", "t_oikiri" })
				{
					var raceids = await conn.GetRows(r => r.GetString(0), $"SELECT ﾚｰｽID FROM {table}");
					Assert.That(raceids, Is.EqualTo(new[] { "old" }), table);
				}
			}
		}

		[Test]
		public async Task GetTrackDistanceExcludesJumpRaces()
		{
			using (var conn = CreateDatabase("track-distance"))
			{
				await conn.CreateOrig();

				foreach (var (raceid, distance, jump, agari, time) in new[] { ("flat", "3000", "0", "33", "187"), ("jump", "3000", "1", "34", "205"), ("jump2", "2750", "1", "34", "205") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID, 馬場, 馬場状態, 距離, 障害) VALUES ('{raceid}', '芝', '良', '{distance}', '{jump}')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 着順, 上り, ﾀｲﾑ変換) VALUES ('{raceid}', '1', '1', '{agari}', '{time}')");
				}

				var rows = await conn.GetTrackDistanceAsync().ToArrayAsync();

				Assert.That(rows, Has.Length.EqualTo(1));
				Assert.That(rows[0].Track, Is.EqualTo("芝"));
				Assert.That(rows[0].TrackCondition, Is.EqualTo("良"));
				Assert.That(rows[0].Distance, Is.EqualTo("3000"));
				Assert.That(rows[0].Time, Is.EqualTo(187f));
				Assert.That(rows[0].LastThreeFurlongs, Is.EqualTo(33f));
			}
		}

		[Test]
		public async Task GetTrackDistanceIgnoresMissingAgari()
		{
			using (var conn = CreateDatabase("track-distance-missing-agari"))
			{
				await conn.CreateOrig();

				foreach (var (raceid, condition, agari) in new[] { ("good", "良", "33"), ("soft", "稍", "0") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID, 馬場, 馬場状態, 距離, 障害) VALUES ('{raceid}', '芝', '{condition}', '1600', '0')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 着順, 上り, ﾀｲﾑ変換) VALUES ('{raceid}', '1', '1', '{agari}', '95')");
				}

				var rows = await conn.GetTrackDistanceAsync().ToArrayAsync();

				Assert.That(rows, Has.Length.EqualTo(2));
				Assert.That(rows.Select(x => x.LastThreeFurlongs), Is.All.EqualTo(33f));
			}
		}

		[Test]
		public async Task UnfinishedRacesAreExcludedFromRacesTrackDistanceAndHistory()
		{
			using (var conn = CreateDatabase("unfinished-races"))
			{
				await conn.CreateOrig();
				await conn.CreateOikiri();
				await conn.ExecuteNonQueryAsync("INSERT INTO t_uma (馬ID, 生年月日) VALUES ('h1', '2020/03/01')");

				foreach (var (raceid, rank, agari, time) in new[] { ("finished", "1", "33", "95"), ("unfinished", "0", "40", "120") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID, ﾚｰｽ名, 開催場所, 馬場, 馬場状態, 距離, ﾗﾝｸ1, 優勝賞金, 開催日, 頭数, 障害) VALUES ('{raceid}', 'r', '東京', '芝', '良', '1600', 'G1古', '100', '2024/01/06', '1', '0')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 馬ID, 着順, 上り, ﾀｲﾑ変換) VALUES ('{raceid}', '1', 'h1', '{rank}', '{agari}', '{time}')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_oikiri (ﾚｰｽID, 馬ID) VALUES ('{raceid}', 'h1')");
				}

				var races = await conn.GetRaceAsync().ToArrayAsync();
				var rows = await conn.GetTrackDistanceAsync().ToArrayAsync();
				var history = await conn.GetRaceDetailsGroupedAsync(new DateTime(2024, 1, 13)).ToArrayAsync();

				Assert.Multiple(() =>
				{
					Assert.That(races.Select(x => x.RaceId), Is.EqualTo(new[] { "finished" }));
					Assert.That(rows.Select(x => (x.Time, x.LastThreeFurlongs)), Is.EqualTo(new[] { (95f, 33f) }));
					Assert.That(history.Select(x => x.Race.RaceId), Is.EqualTo(new[] { "finished" }));
				});
			}
		}

		[Test]
		public async Task GetRaceOddsUsesOnlyLatestAcquisition()
		{
			using (var conn = CreateDatabase("race-odds"))
			{
				await conn.InsertOddsAsync("r1", [(1, 3f, 1.5f, 2f), (2, 4f, 0f, 0f)], new DateTime(2024, 1, 13, 9, 0, 0));
				await conn.InsertOddsAsync("r1", [(1, 2.5f, 1.2f, 0f)], new DateTime(2024, 1, 13, 10, 0, 0));

				var odds = await conn.GetRaceOddsAsync();

				Assert.That(odds.Keys, Is.EqualTo(new[] { "r1" }));
				Assert.That(odds["r1"][(RaceOdds.Now, 1)], Is.EqualTo(new Dictionary<int, (double, double)> { [1] = (2.5, double.NaN) }));
				Assert.That(odds["r1"][(RaceOdds.Now, 2)], Is.EqualTo(new Dictionary<int, (double, double)> { [1] = (1.2, double.NaN) }));
			}
		}

		[Test]
		public async Task OddsPointsAreReplacedAndReadBack()
		{
			using (var conn = CreateDatabase("odds-points"))
			{
				var now = new DateTime(2024, 1, 13, 10, 0, 0);
				await conn.InsertOddsAsync("r1", [(1, 2.5f, 1.2f, 1.5f)], now);
				await conn.InsertOddsPointAsync("r1", 60, 1, new() { ["01"] = ["9.9", "", "1"] }, now);
				await conn.InsertOddsPointAsync("r1", 60, 1, new() { ["01"] = ["3.0", "", "1"] }, now);
				await conn.InsertOddsPointAsync("r1", 60, 1, [], now);
				await conn.InsertOddsPointAsync("r1", RaceOdds.Now, 4, new() { ["0102"] = ["1,234.5", "", "1"] }, now);
				// 予想していないレースは t_odds に行が無く、学習に使えない
				await conn.InsertOddsPointAsync("r2", 60, 1, new() { ["01"] = ["4.0", "", "1"] }, now);

				var odds = await conn.GetRaceOddsAsync();
				var points = await conn.GetOddsPointsAsync("r1");

				Assert.That(odds.Keys, Is.EqualTo(new[] { "r1" }));
				Assert.That(odds["r1"].Get(60, 1, 1).Low, Is.EqualTo(3));
				Assert.That(odds["r1"].Get(RaceOdds.Now, 4, 102).Low, Is.EqualTo(1234.5));
				Assert.That(points.Keys, Is.EqualTo(new[] { (60, 1) }));
				Assert.That(points.Get(60, 1, 1).Low, Is.EqualTo(3));
			}
		}

		[Test]
		public async Task FinalQuinellaIsRequiredOnlyForFinishedRacesWithOddsBeforeStart()
		{
			using (var conn = CreateDatabase("final-quinella"))
			{
				await conn.CreateOrig();
				foreach (var (raceid, rank) in new[] { ("needed", "1"), ("done", "1"), ("unfinished", "0"), ("win-only", "1"), ("no-odds", "1") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID) VALUES ('{raceid}')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 着順) VALUES ('{raceid}', '1', '{rank}')");
				}
				Assert.That(await conn.GetFinalQuinellaTargetsAsync(), Is.Empty);

				Dictionary<string, string[]> odds = new() { ["0102"] = ["12.3"] };
				var now = new DateTime(2024, 1, 13, 10, 0, 0);
				foreach (var raceid in new[] { "needed", "done", "unfinished", "no-result" }) await conn.InsertOddsPointAsync(raceid, RaceOdds.Now, 4, odds, now);
				await conn.InsertOddsPointAsync("done", RaceOdds.Final, 4, odds, now);
				await conn.InsertOddsPointAsync("win-only", 60, 1, odds, now);

				Assert.That(await conn.GetFinalQuinellaTargetsAsync(), Is.EqualTo(new[] { "needed" }));
			}
		}

		[Test]
		public async Task GetValueRacesReturnsOnlyFinishedRacesBeforeDate()
		{
			using (var conn = CreateDatabase("value-races"))
			{
				await conn.CreateOrig();
				await conn.CreateModel();

				foreach (var (raceid, date, rank) in new[] { ("unfinished", "2024/01/06", "0"), ("today", "2024/01/13", "1"), ("past", "2024/01/06", "1") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_h (ﾚｰｽID, 開催日, 距離, 頭数, 障害) VALUES ('{raceid}', '{date}', '1600', '1', '0')");
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_orig_d (ﾚｰｽID, 馬番, 馬ID, 着順) VALUES ('{raceid}', '1', 'h1', '{rank}')");
				}

				var races = await conn.GetValueRacesAsync(new DateTime(2024, 1, 13));

				Assert.That(races.Select(x => x.RaceId), Is.EqualTo(new[] { "past" }));
			}
		}

		[TestCase("626400000", "", 626400000)]
		[TestCase("0", "50000000", 35000000)]
		[TestCase("0", "", 15000000)]
		public async Task GetUmaValuationPrefersOwnPrice(string seri, string offering, double expected)
		{
			using (var conn = CreateDatabase("uma-valuation"))
			{
				await conn.CreateOrig();

				foreach (var (uma, price) in new[] { ("h1", "10000000"), ("h2", "20000000") })
				{
					await conn.ExecuteNonQueryAsync($"INSERT INTO t_uma (馬ID, 生年月日, 父ID, 母父ID, セリ取引価格, 募集情報) VALUES ('{uma}', '2015/03/01', 'f', 'mf', '{price}', '')");
				}

				var valuation = await conn.GetUmaValuation(new Dictionary<string, string>
				{
					["生年月日"] = "2017/03/01",
					["父ID"] = "f",
					["母父ID"] = "mf",
					["馬主ID"] = "",
					["生産者ID"] = "",
					["セリ取引価格"] = seri,
					["募集情報"] = offering,
				});

				Assert.That(double.Parse(valuation), Is.EqualTo(expected).Within(1));
			}
		}

		private static SQLiteControl CreateDatabase(string name)
		{
			var work = Path.Combine(TestContext.CurrentContext.WorkDirectory, name);
			if (Directory.Exists(work)) Directory.Delete(work, true);
			Directory.CreateDirectory(work);
			return new SQLiteControl(Path.Combine(work, "database.sqlite3"), string.Empty, false, false, 1024 * 1024, true);
		}
	}
}
