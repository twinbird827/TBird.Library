using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Data.SQLite;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using TBird.Core;
using TBird.DB;
using TBird.DB.SQLite;

namespace Netkeiba
{
	public static class SQLiteControlExtension
	{
		private static string[] Arr(params string[] arr) => arr;

		private static async Task Create(this SQLiteControl conn, string tablename, string[] columns, string[] keys)
		{
			var arr = columns.Select(x => new Column()
			{
				Name = x,
				Type = "TEXT",
				IsKey = keys.Contains(x)
			}).ToArray();

			await conn.Create(tablename, arr);
		}

		private static async Task Create(this SQLiteControl conn, string tablename, Column[] columns)
		{
			var columnString = columns.Select(x => x.GetColumn()).GetString(",");
			var keyString = columns.Where(x => x.IsKey).Select(x => x.Name).GetString(",");

			await conn.ExecuteNonQueryAsync($"CREATE TABLE IF NOT EXISTS {tablename} ({columnString}, PRIMARY KEY ({keyString}));");
		}

		private static async Task InsertAsync(this SQLiteControl conn, string tablename, Dictionary<string, string> x)
		{
			var keyString = x.Keys.GetString(",");
			var prmString = x.Keys.Select(x => "?").GetString(",");
			var sql = $"REPLACE INTO {tablename} ({keyString}) VALUES ({prmString})";
			var prm = x.Keys.Select(k => SQLiteUtil.CreateParameter(DbType.Object, x[k])).ToArray();
			await conn.ExecuteNonQueryAsync(sql, prm);
		}

		private static async Task<bool> Exists(this SQLiteControl conn, string tablename, string columnname, object value)
		{
			var sql = $@"SELECT COUNT(*) FROM {tablename} WHERE {columnname} = ?";
			var cnt = await conn.ExecuteScalarAsync(sql, SQLiteUtil.CreateParameter(DbType.Object, value));
			return cnt.Int32() > 0;
		}

		public static Task<bool> ExistsOrigAsync(this SQLiteControl conn, string raceid)
		{
			return conn.Exists("t_orig_h", "ﾚｰｽID", raceid);
		}

		public class Column
		{
			public string GetColumn() => $"{Name} {Type}";

			public required string Name { get; set; }

			public required string Type { get; set; }

			public bool IsKey { get; set; }
		}

		/// <summary>
		/// 教育ﾃﾞｰﾀ作成用ﾃｰﾌﾞﾙを削除します。
		/// </summary>
		/// <param name="conn"></param>
		/// <returns></returns>
		public static async Task DropSTEP1(this SQLiteControl conn)
		{
			await conn.ExecuteNonQueryAsync("DROP TABLE IF EXISTS t_orig_h");
			await conn.ExecuteNonQueryAsync("DROP TABLE IF EXISTS t_orig_d");
			await conn.ExecuteNonQueryAsync("DROP TABLE IF EXISTS t_uma");
		}

		/// <summary>
		/// 確定前のﾃﾞｰﾀを削除します。
		/// </summary>
		/// <param name="conn"></param>
		/// <returns></returns>
		public static async Task RemoveShortageMissingDatasAsync(this SQLiteControl conn)
		{
			var getDatetimeSql = "SELECT MIN(開催日) FROM t_orig_h WHERE ﾚｰｽID IN (SELECT ﾚｰｽID FROM t_orig_d WHERE CAST(着順 AS REAL) = 0)";
			if (await conn.ExistsColumn("t_orig_d", "ﾚｰｽID") && DateTime.TryParse(await conn.ExecuteScalarAsync<string>(getDatetimeSql), out DateTime datetime))
			{
				var parameter = SQLiteUtil.CreateParameter(DbType.String, datetime.ToString("yyyy/MM/dd"));
				await conn.BeginTransaction();
				await conn.ExecuteNonQueryAsync("DELETE FROM t_orig_d WHERE ﾚｰｽID IN (SELECT ﾚｰｽID FROM t_orig_h WHERE 開催日 >= ?)", parameter);
				await conn.ExecuteNonQueryAsync("DELETE FROM t_oikiri WHERE ﾚｰｽID IN (SELECT ﾚｰｽID FROM t_orig_h WHERE 開催日 >= ?)", parameter);
				await conn.ExecuteNonQueryAsync("DELETE FROM t_orig_h WHERE 開催日 >= ?", parameter);
				conn.Commit();
			}
		}

		/// <summary>
		/// 最後に確定ﾃﾞｰﾀを取得した月を取得します。
		/// </summary>
		/// <param name="conn"></param>
		/// <returns></returns>
		public static async Task<DateTime> GetLastMonth(this SQLiteControl conn)
		{
			var datestring = await conn.ExistsColumn("t_orig_h", "ﾚｰｽID")
				? await conn.ExecuteScalarAsync("SELECT IFNULL(MAX(開催日), '2010/01/01') FROM t_orig_h").RunAsync(x => x.Str())
				: "2010/01/01";
			return DateTime.Parse(datestring);
		}

		/// <summary>ﾚｰｽﾍｯﾀﾞ</summary>
		private static readonly string[] col_orig_h = Arr("ﾚｰｽID", "ﾚｰｽ名", "開催日", "開催日数", "開催場所", "ﾗﾝｸ1", "ﾗﾝｸ2", "回り", "距離", "天候", "馬場", "馬場状態", "優勝賞金", "頭数", "障害");

		/// <summary>ﾚｰｽ明細</summary>
		private static readonly string[] col_orig_d = Arr("ﾚｰｽID", "着順", "枠番", "馬番", "馬ID", "馬性", "馬齢", "斤量", "騎手名", "騎手ID", "ﾀｲﾑ", "ﾀｲﾑ変換", "着差", "ﾀｲﾑ指数", "通過", "上り", "単勝", "人気", "体重", "増減", "備考", "調教場所", "調教師名", "調教師ID", "馬主名", "馬主ID", "賞金");

		private static readonly string[] col_uma = Arr("馬ID", "馬名", "父ID", "母父ID", "生年月日", "調教師ID", "調教師名", "馬主ID", "馬主名", "生産者ID", "生産者名", "セリ取引価格", "募集情報", "評価額");

		public static async Task CreateOrig(this SQLiteControl conn)
		{
			await conn.Create(
				"t_orig_h",
				col_orig_h,
				Arr("ﾚｰｽID")
			);

			await conn.Create(
				"t_orig_d",
				col_orig_d,
				Arr("ﾚｰｽID", "馬番")
			);

			await conn.Create(
				"t_uma",
				col_uma,
				Arr("馬ID")
			);

			// 備考はほとんどの馬で空なので、列の値では取り直し済みかを区別できない
			await conn.Create(
				"t_bikou_done",
				Arr("ﾚｰｽID"),
				Arr("ﾚｰｽID")
			);
		}

		/// <summary>備考を取り直していないﾚｰｽIDを昇順で返す</summary>
		public static async IAsyncEnumerable<string> GetBikouTargets(this SQLiteControl conn)
		{
			var sql = @$"
SELECT ﾚｰｽID FROM t_orig_h WHERE ﾚｰｽID NOT IN (SELECT ﾚｰｽID FROM t_bikou_done) ORDER BY ﾚｰｽID
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return x["ﾚｰｽID"].Str();
			}
		}

		/// <summary>ﾚｰｽの各馬の備考を書き換え、取り直し済みにする</summary>
		public static async Task UpdateBikouAsync(this SQLiteControl conn, string raceid, List<Dictionary<string, string>> racearr)
		{
			foreach (var x in racearr)
			{
				await conn.ExecuteNonQueryAsync("UPDATE t_orig_d SET 備考 = ? WHERE ﾚｰｽID = ? AND 馬番 = ?",
					SQLiteUtil.CreateParameter(DbType.String, x["備考"]),
					SQLiteUtil.CreateParameter(DbType.String, raceid),
					SQLiteUtil.CreateParameter(DbType.String, x["馬番"])
				);
			}
			await conn.InsertAsync("t_bikou_done", new Dictionary<string, string>() { ["ﾚｰｽID"] = raceid });
		}

		public static async Task InsertOrigAsync(this SQLiteControl conn, List<Dictionary<string, string>> racearr)
		{
			var first = true;

			foreach (var x in racearr)
			{
				if (first)
				{
					string ToValue(string s)
					{
						switch (s)
						{
							case "優勝賞金":
								return racearr.Sum(x => x["賞金"].GetDouble()).Str();
							case "頭数":
								return racearr.Count.Str();
							case "障害":
								return racearr.Any(x => x["ﾗﾝｸ1"].Contains("障")) ? "1" : "0";
							default:
								return x[s];
						}
					}
					first = false;
					await conn.InsertAsync("t_orig_h", col_orig_h.ToDictionary(s => s, s => ToValue(s)));
					await conn.InsertAsync("t_bikou_done", new Dictionary<string, string>() { ["ﾚｰｽID"] = x["ﾚｰｽID"] });
				}
				await conn.InsertAsync("t_orig_d", col_orig_d.ToDictionary(s => s, s => x[s]));
				await conn.InsertUmaInfoAsync(x["馬ID"], x["馬名"]);
			}
		}

		public static async Task InsertShutsubaAsync(this SQLiteControl conn, List<Dictionary<string, string>> racearr)
		{
			var first = true;

			foreach (var x in racearr)
			{
				if (first)
				{
					string ToValue(string s)
					{
						switch (s)
						{
							case "頭数":
								return racearr.Count.Str();
							case "障害":
								return racearr.Any(x => x["ﾗﾝｸ1"].Contains("障")) ? "1" : "0";
							default:
								return x[s];
						}
					}
					first = false;
					await conn.InsertAsync("t_orig_h", col_orig_h.ToDictionary(s => s, s => ToValue(s)));
				}
				await conn.InsertAsync("t_orig_d", col_orig_d.ToDictionary(s => s, s => x[s]));
				await conn.InsertUmaInfoAsync(x["馬ID"], x["馬名"]);
			}
		}

		public static async Task InsertUmaInfoAsync(this SQLiteControl conn, string uma, string name)
		{
			if (0 == await conn.ExecuteScalarAsync("SELECT COUNT(*) FROM t_uma WHERE 馬ID = ?", SQLiteUtil.CreateParameter(DbType.Object, uma)).RunAsync(x => x.GetInt32()))
			{
				var info = await NetkeibaGetter.GetUmaInfo(uma, name);

				info["評価額"] = await conn.GetUmaValuation(info);

				await conn.InsertAsync("t_uma", info);
			}
		}

		public static async Task<string> GetUmaValuation(this SQLiteControl conn, Dictionary<string, string> dic)
		{
			var sql = $@"
WITH vv_uma AS (SELECT * FROM (SELECT 生年月日, MAX(セリ取引価格 * 1, 募集情報 * 0.7) 購入額, 馬主ID, 父ID, 母父ID, 生産者ID FROM t_uma) WHERE 購入額 > 0),
vvv_uma AS (SELECT * FROM vv_uma WHERE 生年月日 < ?)
SELECT COALESCE(
	NULLIF(MAX(? * 1, ? * 0.7), 0),
	(SELECT AVG(購入額) FROM vvv_uma WHERE 父ID = ? AND 母父ID = ?),
	(SELECT AVG(購入額) FROM vvv_uma WHERE 父ID = ?),
	(SELECT AVG(購入額) FROM vvv_uma WHERE 母父ID = ?),
	(SELECT AVG(購入額) FROM vvv_uma WHERE 馬主ID = ?),
	(SELECT AVG(購入額) FROM vvv_uma WHERE 生産者ID = ?),
	(SELECT AVG(購入額) FROM vvv_uma),
	(SELECT AVG(購入額) FROM vv_uma)
)";

			var parameters = new[]
			{
				SQLiteUtil.CreateParameter(DbType.String, dic["生年月日"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["セリ取引価格"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["募集情報"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["父ID"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["母父ID"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["父ID"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["母父ID"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["馬主ID"]),
				SQLiteUtil.CreateParameter(DbType.String, dic["生産者ID"]),
			};

			return await conn.ExecuteScalarAsync(sql, parameters).RunAsync(x => x.Str());
		}

		public static async Task CreateOikiri(this SQLiteControl conn)
		{
			if (await conn.ExistsColumn("t_oikiri", "ﾚｰｽID")) return;

			await conn.Create(
				"t_oikiri",
				Arr("ﾚｰｽID", "枠番", "馬番", "馬ID", "コース", "馬場", "乗り役", "時間1", "時間2", "時間3", "時間4", "時間5", "時間評価1", "時間評価2", "時間評価3", "時間評価4", "時間評価5", "脚色", "一言", "評価"),
				Arr("ﾚｰｽID", "馬ID")
			);
		}

		public static async IAsyncEnumerable<string> GetOikiriTargets(this SQLiteControl conn)
		{
			var sql = @$"
SELECT ﾚｰｽID FROM t_orig_h WHERE ﾚｰｽID NOT IN (SELECT ﾚｰｽID FROM t_oikiri)
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return x["ﾚｰｽID"].Str();
			}
		}

		public static async Task InsertOikiriAsync(this SQLiteControl conn, string raceid)
		{
			if (!await conn.Exists("t_oikiri", "ﾚｰｽID", raceid))
			{
				var racearr = await NetkeibaGetter.GetOikiris(raceid);
				foreach (var x in racearr)
				{
					await conn.InsertAsync("t_oikiri", x);
				}
			}
		}

		public static async IAsyncEnumerable<string> GetUmaTargets(this SQLiteControl conn)
		{
			var sql = @$"
SELECT DISTINCT 馬ID FROM (SELECT 父ID 馬ID FROM t_uma UNION ALL SELECT 母父ID 馬ID FROM t_uma) WHERE 馬ID NOT IN (SELECT 馬ID FROM t_uma) AND 馬ID <> '' AND 馬ID IS NOT NULL ORDER BY 馬ID
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return x["馬ID"].Str();
			}
		}

		/// <summary>
		/// 教育ﾃﾞｰﾀ作成用ﾃｰﾌﾞﾙを削除します。
		/// </summary>
		/// <param name="conn"></param>
		/// <returns></returns>
		public static async Task DropSTEP2(this SQLiteControl conn)
		{
			await conn.ExecuteNonQueryAsync("DROP TABLE IF EXISTS t_model");
		}

		public static async Task CreateModel(this SQLiteControl conn)
		{
			await conn.Create(
				"t_model",
				[
					new Column() { Name = "Label", Type = "INTEGER", IsKey = false },
					new Column() { Name = "RaceId", Type = "TEXT", IsKey = true },
					new Column() { Name = "Horse", Type = "TEXT", IsKey = true },
					new Column() { Name = "Features", Type = "BLOB", IsKey = false },
				]
			);
		}

		public static async Task<bool> ExistsModelTableAsync(this SQLiteControl conn)
		{
			return await conn.ExistsColumn("t_model", "RaceId");
		}

		/// <summary>t_model の先頭行の BLOB 長が現在の OptimizedHorseFeatures と一致するか（行が無ければ true）</summary>
		public static async Task<bool> IsModelBlobLengthCurrentAsync(this SQLiteControl conn)
		{
			var length = await conn.ExecuteScalarAsync("SELECT length(Features) FROM t_model LIMIT 1");
			return length == null || length is DBNull || length.Int32() == OptimizedHorseFeatures.BlobLength;
		}

		/// <summary>予想時に取得した単勝・複勝の履歴（t_odds）と、時点・券種ごとのオッズ（t_odds_point）。再取得できないので STEP1 の作り直しでも消さない</summary>
		public static async Task CreateOdds(this SQLiteControl conn)
		{
			await conn.Create("t_odds", Arr("ﾚｰｽID", "馬番", "取得日時", "単勝", "複勝下限", "複勝上限"), Arr("ﾚｰｽID", "馬番", "取得日時"));
			await conn.Create("t_odds_point", Arr("ﾚｰｽID", "分前", "種類", "取得日時", "オッズ"), Arr("ﾚｰｽID", "分前", "種類"));
		}

		/// <summary>1 レース・1 時点・1 券種のオッズを残す。空なら書かない</summary>
		/// <param name="minutes">発走の何分前か</param>
		/// <param name="odds">NetkeibaGetter.GetOdds の値</param>
		public static async Task InsertOddsPointAsync(this SQLiteControl conn, string raceid, int minutes, int type, Dictionary<string, string[]> odds, DateTime acquired)
		{
			if (odds.Count == 0) return;

			await conn.CreateOdds();
			await conn.InsertAsync("t_odds_point", new Dictionary<string, string>()
			{
				["ﾚｰｽID"] = raceid,
				["分前"] = minutes.ToString(),
				["種類"] = type.ToString(),
				["取得日時"] = acquired.ToString("yyyy/MM/dd HH:mm:ss"),
				["オッズ"] = JsonSerializer.Serialize(odds),
			});
		}

		/// <summary>複勝下限・上限が 0 以下か NaN の馬はその列を NULL で書く</summary>
		public static async Task InsertOddsAsync(this SQLiteControl conn, string raceid, IEnumerable<(int umaban, float odds, float placeLow, float placeHigh)> odds, DateTime acquired)
		{
			await conn.CreateOdds();

			var date = acquired.ToString("yyyy/MM/dd HH:mm:ss");
			foreach (var (umaban, value, placeLow, placeHigh) in odds)
			{
				var row = new Dictionary<string, string>()
				{
					["ﾚｰｽID"] = raceid,
					["馬番"] = umaban.ToString(),
					["取得日時"] = date,
					["単勝"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
				};
				// REPLACE INTO で書かない列は NULL になる
				if (0 < placeLow) row["複勝下限"] = placeLow.ToString(System.Globalization.CultureInfo.InvariantCulture);
				if (0 < placeHigh) row["複勝上限"] = placeHigh.ToString(System.Globalization.CultureInfo.InvariantCulture);
				await conn.InsertAsync("t_odds", row);
			}
		}

		/// <summary>結果が出ていて、「今」の馬連はあるが確定の馬連が無いﾚｰｽの ID を返す</summary>
		public static async Task<string[]> GetFinalQuinellaTargetsAsync(this SQLiteControl conn)
		{
			await conn.CreateOdds();

			// 予想中のﾚｰｽは着順 0 で一時的に入っている
			var sql = $@"
SELECT p.ﾚｰｽID
FROM   t_odds_point p
WHERE  p.分前 = '{RaceOdds.Now}' AND p.種類 = '4'
AND    NOT EXISTS (SELECT 1 FROM t_odds_point f WHERE f.ﾚｰｽID = p.ﾚｰｽID AND f.分前 = '{RaceOdds.Final}' AND f.種類 = '4')
AND    EXISTS (SELECT 1 FROM t_orig_h h, t_orig_d d WHERE h.ﾚｰｽID = p.ﾚｰｽID AND d.ﾚｰｽID = h.ﾚｰｽID AND CAST(d.着順 AS REAL) > 0)
ORDER BY p.ﾚｰｽID
";
			return (await conn.GetRows(r => r.GetString(0), sql)).ToArray();
		}

		/// <summary>t_odds にある全ﾚｰｽの発走前と確定のオッズをﾚｰｽIDごとに返す。「今」の単勝・複勝は t_odds の値で、複数回取得していれば最も遅い回を使う</summary>
		public static async Task<Dictionary<string, RaceOdds>> GetRaceOddsAsync(this SQLiteControl conn)
		{
			await conn.CreateOdds();

			var sql = @"
SELECT ﾚｰｽID, CAST(馬番 AS INTEGER), CAST(単勝 AS REAL), CAST(複勝下限 AS REAL), CAST(複勝上限 AS REAL)
FROM   t_odds
WHERE  (ﾚｰｽID, 取得日時) IN (SELECT ﾚｰｽID, MAX(取得日時) FROM t_odds GROUP BY ﾚｰｽID)
";
			static double Number(DbDataReader r, int i) => !r.IsDBNull(i) && r.GetDouble(i) is var x && 0 < x ? x : double.NaN;
			var rows = await conn.GetRows(r => (RaceId: r.GetString(0), Umaban: (int)r.GetInt64(1), Win: Number(r, 2), Low: Number(r, 3), High: Number(r, 4)), sql);
			var results = rows.GroupBy(x => x.RaceId).ToDictionary(g => g.Key, g => new RaceOdds
			{
				[(RaceOdds.Now, 1)] = g.ToDictionary(x => x.Umaban, x => (x.Win, double.NaN)),
				[(RaceOdds.Now, 2)] = g.ToDictionary(x => x.Umaban, x => (x.Low, x.High)),
			});
			await conn.ReadOddsPointsAsync(string.Empty, results);
			return results;
		}

		/// <summary>1 ﾚｰｽの、「今」以外の時点（確定を含む）のオッズを返す</summary>
		public static async Task<RaceOdds> GetOddsPointsAsync(this SQLiteControl conn, string raceid)
		{
			await conn.CreateOdds();

			var odds = new RaceOdds();
			await conn.ReadOddsPointsAsync($"WHERE ﾚｰｽID = ? AND 分前 <> '{RaceOdds.Now}'", new() { [raceid] = odds }, SQLiteUtil.CreateParameter(DbType.String, raceid));
			return odds;
		}

		/// <summary>t_odds_point の行を、results にあるﾚｰｽだけ results へ足す</summary>
		private static async Task ReadOddsPointsAsync(this SQLiteControl conn, string where, Dictionary<string, RaceOdds> results, params SQLiteParameter[] parameters)
		{
			using var reader = await conn.ExecuteReaderAsync($"SELECT ﾚｰｽID, CAST(分前 AS INTEGER), CAST(種類 AS INTEGER), オッズ FROM t_odds_point {where}", parameters);
			while (await reader.ReadAsync())
			{
				if (!results.TryGetValue(reader.GetString(0), out var odds)) continue;
				odds[((int)reader.GetInt64(1), (int)reader.GetInt64(2))] = NetkeibaGetter.ParseNumbers(JsonSerializer.Deserialize<Dictionary<string, string[]>>(reader.GetString(3)).NotNull());
			}
		}

		public static async Task InsertModelAsync(this SQLiteControl conn, OptimizedHorseFeatures[] features)
		{
			foreach (var x in features)
			{
				var parameters = new[]
				{
					SQLiteUtil.CreateParameter(DbType.Int32, x.Label),
					SQLiteUtil.CreateParameter(DbType.String, x.RaceId),
					SQLiteUtil.CreateParameter(DbType.String, x.Horse),
					SQLiteUtil.CreateParameter(DbType.Object, x.Serialize()),
				};
				await conn.ExecuteNonQueryAsync($"REPLACE INTO t_model (Label, RaceId, Horse, Features) VALUES (?, ?, ?, ?)", parameters);
			}
		}

		public static async IAsyncEnumerable<Race> GetRaceAsync(this SQLiteControl conn)
		{
			// 予想中のﾚｰｽは着順 0 で一時的に入っている
			var sql = @"
SELECT h.ﾚｰｽID, h.ﾚｰｽ名, h.開催場所, h.距離, h.馬場, h.馬場状態, h.ﾗﾝｸ1, h.優勝賞金, h.開催日, h.頭数
FROM   t_orig_h h
WHERE  CAST(h.障害 AS INTEGER) = 0
AND    EXISTS (SELECT 1 FROM t_orig_d d WHERE d.ﾚｰｽID = h.ﾚｰｽID AND CAST(d.着順 AS REAL) > 0)
ORDER BY h.開催日, h.ﾚｰｽID
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return new Race(x);
			}
		}

		public static async IAsyncEnumerable<TrackConditionDistance> GetTrackDistanceAsync(this SQLiteControl conn)
		{
			var sql = @"
WITH
v_orig AS (SELECT 馬場, 馬場状態, 距離, NULLIF(CAST(上り AS REAL), 0) 上り, CAST(ﾀｲﾑ変換 AS REAL) ﾀｲﾑ変換 FROM t_orig_h h, t_orig_d d WHERE h.ﾚｰｽID = d.ﾚｰｽID AND CAST(h.障害 AS INTEGER) = 0 AND CAST(d.着順 AS REAL) > 0),
v_group1 AS (SELECT 馬場, 馬場状態, 距離, AVG(上り) 上り, AVG(ﾀｲﾑ変換) ﾀｲﾑ変換, COUNT(*) CNT FROM v_orig GROUP BY 馬場, 馬場状態, 距離),
v_group2 AS (SELECT 馬場, 距離, AVG(上り) 上り, AVG(ﾀｲﾑ変換) ﾀｲﾑ変換 FROM v_orig GROUP BY 馬場, 距離),
v_baba AS (SELECT DISTINCT 馬場状態 FROM v_group1)
SELECT o2.馬場, b.馬場状態, o2.距離, (CASE WHEN o1.CNT > 100 THEN o1.上り ELSE o2.上り END) 上り, (CASE WHEN o1.CNT > 100 THEN o1.ﾀｲﾑ変換 ELSE o2.ﾀｲﾑ変換 END) ﾀｲﾑ変換 FROM v_group2 o2 CROSS JOIN v_baba b LEFT JOIN v_group1 o1 ON o2.馬場 = o1.馬場 AND b.馬場状態 = o1.馬場状態 AND o2.距離 = o1.距離
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return new TrackConditionDistance(x);
			}
		}

		public static string GetRaceDetailSql()
		{
			return @"
SELECT h.ﾚｰｽID, h.ﾚｰｽ名, h.開催場所, h.距離, h.馬場, h.馬場状態, h.ﾗﾝｸ1, h.優勝賞金, h.開催日, h.頭数,
       d.枠番, d.馬番, d.馬ID, d.騎手ID, d.調教師ID, u.父ID, u.母父ID, u.生産者ID, d.着順, d.ﾀｲﾑ変換, (h.優勝賞金 / MIN(d.着順, h.頭数)) 賞金, u.評価額, u.生年月日, d.斤量, d.通過, d.上り, d.馬性, d.ﾀｲﾑ指数, d.着差, CAST(d.体重 AS REAL) 体重, CAST(d.増減 AS REAL) 増減, CAST(d.単勝 AS REAL) 単勝,
       o.コース, o.馬場, o.乗り役, o.時間1, o.時間2, o.時間3, o.時間4, o.時間5, o.時間評価1, o.時間評価2, o.時間評価3, o.時間評価4, o.時間評価5, o.脚色, o.一言, o.評価
FROM   t_orig_h h
CROSS JOIN t_orig_d d ON h.ﾚｰｽID = d.ﾚｰｽID
CROSS JOIN t_uma u ON d.馬ID = u.馬ID
CROSS JOIN t_oikiri o ON d.ﾚｰｽID = o.ﾚｰｽID AND d.馬ID = o.馬ID
WHERE  1 = 1
";
		}

		public static async IAsyncEnumerable<(Race Race, RaceDetail[] Details)> GetRaceDetailsGroupedAsync(this SQLiteControl conn, DateTime date)
		{
			// 予想中のﾚｰｽは着順 0 で一時的に入っている
			var sql = $@"{GetRaceDetailSql()}
AND CAST(h.障害 AS INTEGER) = 0 AND h.開催日 < ? AND CAST(d.着順 AS REAL) > 0
ORDER BY h.開催日 ASC, h.ﾚｰｽID ASC, d.馬番 ASC
";
			var parameters = new[]
			{
				SQLiteUtil.CreateParameter(DbType.Object, date.ToString("yyyy/MM/dd")),
			};

			using var reader = await conn.ExecuteReaderAsync(sql, parameters);

			Race? currentRace = null;
			var buffer = new List<RaceDetail>();

			while (await reader.ReadAsync())
			{
				var raceid = reader.GetValue(0).Str();
				if (currentRace != null && currentRace.RaceId != raceid)
				{
					yield return (currentRace, buffer.ToArray());
					buffer.Clear();
				}
				if (currentRace == null || currentRace.RaceId != raceid)
				{
					currentRace = new Race(reader);
				}
				buffer.Add(new RaceDetail(reader, currentRace));
			}

			if (currentRace != null && buffer.Count > 0)
			{
				yield return (currentRace, buffer.ToArray());
			}
		}

		public static async IAsyncEnumerable<RaceDetail> GetRaceDetailsAsync(this SQLiteControl conn, Race race)
		{
			var sql = $@"{GetRaceDetailSql()}
AND h.ﾚｰｽID = ?
ORDER BY h.開催日 DESC, h.ﾚｰｽID ASC, d.馬番 ASC
";
			var parameters = new[]
			{
				SQLiteUtil.CreateParameter(DbType.String, race.RaceId),
			};

			foreach (var x in await conn.GetRows(sql, parameters))
			{
				yield return new RaceDetail(x, race);
			}
		}

		// 障害や追切の無い出走も過去の走に数えるので、GetRaceDetailSql と違って行を絞らない。d 以降の列は ValueRun.Create の並び
		private static string GetValueRaceSql(string features, string join) => $@"
SELECT h.ﾚｰｽID, h.開催日, h.開催場所, h.馬場, h.馬場状態, CAST(h.距離 AS INTEGER), CAST(h.頭数 AS REAL), CAST(h.障害 AS INTEGER),
       d.馬ID, d.騎手ID, d.調教師ID, d.馬主ID, u.馬主ID, u.生産者ID, u.父ID, u.母父ID, CAST(d.馬番 AS INTEGER), CAST(d.着順 AS REAL), CAST(d.単勝 AS REAL), CAST(d.ﾀｲﾑ変換 AS REAL), CAST(d.上り AS REAL), d.通過, d.ﾀｲﾑ指数, d.備考{features}
FROM   t_orig_h h
CROSS JOIN t_orig_d d ON h.ﾚｰｽID = d.ﾚｰｽID
LEFT JOIN t_uma u ON d.馬ID = u.馬ID
{join}
";

		/// <summary>date より前の結果の出た全ﾚｰｽ（障害を含む）を、t_model の特徴量付きで返す</summary>
		public static Task<ValueRace[]> GetValueRacesAsync(this SQLiteControl conn, DateTime date)
		{
			// 予想中のﾚｰｽは着順 0 で一時的に入っている
			var sql = GetValueRaceSql(", m.Features", "LEFT JOIN t_model m ON d.ﾚｰｽID = m.RaceId AND d.馬ID = m.Horse") + "WHERE h.開催日 < ? AND CAST(d.着順 AS REAL) > 0";
			return conn.ReadValueRacesAsync(sql, date.ToString("yyyy/MM/dd"));
		}

		/// <summary>出馬表 1 ﾚｰｽを、単勝のある馬だけで返す</summary>
		/// <param name="features">馬ID ごとの特徴量</param>
		public static async Task<ValueRace> GetValueRaceAsync(this SQLiteControl conn, string raceid, Dictionary<string, float[]> features)
		{
			var sql = GetValueRaceSql(string.Empty, string.Empty) + "WHERE h.ﾚｰｽID = ? AND CAST(d.単勝 AS REAL) > 0";
			return (await conn.ReadValueRacesAsync(sql, raceid, features)).Single();
		}

		private static async Task<ValueRace[]> ReadValueRacesAsync(this SQLiteControl conn, string sql, string parameter, Dictionary<string, float[]>? features = null)
		{
			var strings = new Dictionary<string, string>();
			// 同じ ID の文字列が繰り返すので 1 つを使い回す
			string Intern(string x) => strings.TryGetValue(x, out var value) ? value : strings[x] = x;

			var races = new Dictionary<string, (Func<ValueRun[], ValueRace> Create, List<ValueRun> Runs)>();
			using (var reader = await conn.ExecuteReaderAsync(sql, SQLiteUtil.CreateParameter(DbType.String, parameter)))
			{
				while (await reader.ReadAsync())
				{
					var raceid = reader.GetString(0);
					if (!races.TryGetValue(raceid, out var race))
					{
						var (date, place, track, condition) = (reader.GetValue(1).Date(), Intern(reader.GetValue(2).Str()), reader.GetValue(3).Str(), Intern(reader.GetValue(4).Str()));
						var (distance, heads, jump) = ((int)reader.GetInt64(5), reader.GetDouble(6), reader.GetInt64(7) != 0);
						races[raceid] = race = (runs => new ValueRace(raceid, date, place, track == "芝", condition, distance, heads, jump, runs), []);
					}
					var run = ValueRun.Create(reader, 8, Intern);
					if (features != null) run.Features = features.GetValueOrDefault(run.Horse);
					race.Runs.Add(run);
				}
			}
			return races.Values.Select(x => x.Create(x.Runs.ToArray())).ToArray();
		}

		public static async IAsyncEnumerable<string> GetAlreadyCreatedRacesAsync(this SQLiteControl conn)
		{
			var sql = @"
SELECT DISTINCT RaceId
FROM   t_model h
";

			foreach (var x in await conn.GetRows(sql))
			{
				yield return x["RaceId"].Str();
			}
		}

		public static async Task<OptimizedHorseFeatures[]> GetModelAsync(this SQLiteControl conn, DateTime start, DateTime end)
		{
			var sql = @"
SELECT m.*
FROM   t_orig_h h, t_model m
WHERE  CAST(h.開催日数 AS INTEGER) BETWEEN ? AND ?
AND    h.ﾚｰｽID                 = m.RaceId
AND    CAST(h.障害 AS INTEGER) = 0
";
			var parameters = new[]
			{
				SQLiteUtil.CreateParameter(DbType.Int32, start.ToTotalDays()),
				SQLiteUtil.CreateParameter(DbType.Int32, end.ToTotalDays()),
			};

			var dbarr = await conn.GetRows(sql, parameters);

			var results = dbarr.SelectInParallel(x =>
			{
				OptimizedHorseFeatures model;
				try
				{
					model = OptimizedHorseFeatures.Deserialize(x).NotNull();
				}
				catch (Exception ex)
				{
					MessageService.Debug(ex.ToString());
					throw;
				}
				return model;
			});

			return results;
		}

		public static async IAsyncEnumerable<Race> GetShutsubaRaceAsync(this SQLiteControl conn, string raceid)
		{
			var sql = $@"
SELECT h.ﾚｰｽID, h.ﾚｰｽ名, h.開催場所, h.距離, h.馬場, h.馬場状態, h.ﾗﾝｸ1, h.優勝賞金, h.開催日, h.頭数
FROM   t_orig_h h
WHERE  h.ﾚｰｽID = ?
ORDER BY h.開催日, h.ﾚｰｽID
";

			foreach (var x in await conn.GetRows(sql, SQLiteUtil.CreateParameter(DbType.String, raceid)))
			{
				yield return new Race(x);
			}
		}

		public static async Task DeleteOrigAsync(this SQLiteControl conn, string raceid)
		{
			var parameters = new[]
			{
				SQLiteUtil.CreateParameter(DbType.String, raceid)
			};

			await conn.ExecuteNonQueryAsync($"DELETE FROM t_orig_d WHERE ﾚｰｽID = ?", parameters);
			await conn.ExecuteNonQueryAsync($"DELETE FROM t_orig_h WHERE ﾚｰｽID = ?", parameters);
		}

	}
}