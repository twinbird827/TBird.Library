using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TBird.Core;
using TBird.Web;

namespace Netkeiba
{
	public static class NetkeibaGetter
	{
		private static string[] Arr(params string[] arr) => arr;

		/// <summary>券種（1 単勝・2 複勝・4 馬連）のオッズを、ゼロ埋め 2 桁の馬番（馬連は 2 頭分の 4 桁）ごとに API の配列のまま返す。取れなければ空</summary>
		public static async Task<Dictionary<string, string[]>> GetOdds(string raceid, int type)
		{
			try
			{
				var str = await WebUtil.GetStringAsync($"https://race.netkeiba.com/api/api_get_jra_odds.html?race_id={raceid}&type={type}&action=update");
				if (!string.IsNullOrEmpty(str)) return ParseOdds(str, type);
			}
			catch (Exception ex)
			{
				MessageService.Debug($"オッズ取得エラー: {ex.Message}");
			}
			return new Dictionary<string, string[]>();
		}

		/// <summary>オッズ API の応答から券種の値を取り出す。値は単勝 ["6.6", "", "1"]、複勝 ["6.7", "9.1", "11"]（下限・上限・人気）</summary>
		public static Dictionary<string, string[]> ParseOdds(string json, int type)
		{
			using var doc = System.Text.Json.JsonDocument.Parse(json);
			return doc.RootElement.GetProperty("data").GetProperty("odds").GetProperty(type.ToString())
				.EnumerateObject()
				.ToDictionary(x => x.Name, x => x.Value.EnumerateArray().Select(v => v.GetString() ?? "").ToArray());
		}

		/// <summary>ParseOdds の値を数値に直す。キーは馬番（馬連は小さい馬番 × 100 + 大きい馬番）、High は複勝の上限。取消の馬の文字と 0 は欠損にする</summary>
		public static Dictionary<int, (double Low, double High)> ParseNumbers(Dictionary<string, string[]> odds)
		{
			static double Parse(string? s) => double.TryParse(s, NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var x) && 0 < x ? x : double.NaN;

			return odds.ToDictionary(x => int.Parse(x.Key, CultureInfo.InvariantCulture), x => (Parse(x.Value.ElementAtOrDefault(0)), Parse(x.Value.ElementAtOrDefault(1))));
		}

		public static async Task<List<Dictionary<string, string>>> GetRaceResults(string raceid)
		{
			var arr = new List<Dictionary<string, string>>();

			var raceurl = $"https://db.netkeiba.com/race/{raceid}";

			using (var raceparser = await AppUtil.GetDocument(true, raceurl))
			{
				var racetable = raceparser.GetElementsByClassName("race_table_01 nk_tb_common").FirstOrDefault() as IHtmlTableElement;

				if (racetable == null) return arr;

				// *****
				// 「ダ左1200m / 天候 : 晴 / ダート : 良 / 発走 : 10:01」この部分を取得して分類する
				var spans = raceparser.GetElementsByTagName("span").Select(x => x.GetInnerHtml().Replace("\n", ""))
					.Where(x => x.Contains("発走"))
					.Select(x => x.Split('/'))
					.First(x => 3 < x.Length);

				// 1文字目(ダ or 芝 or 障)
				var left = spans[0].Left(1);
				// 2文字目(左 or 右)。障害ﾚｰｽは"障"
				var mawari = left == "障" ? left : spans[0].Mid(1, 1);
				// 距離
				var kyori = Regex.Match(spans[0], @"\d{3,}").Value;
				// 天候
				var tenki = spans[1].Split(":")[1].Trim();
				// 馬場(芝 or ダート)
				var baba = spans[2].Split(":")[0].Trim();
				// 馬場状態
				var cond = spans[2].Split(":")[1].Trim().Replace(" ダート", "");

				// *****
				// 「2014年7月26日 3回中京7日目 2歳未勝利  (混)[指](馬齢)」この部分を取得して分類する
				var details = raceparser.GetElementsByClassName("smalltxt").First().GetInnerHtml().Split(' ');
				// 開催日
				var date = DateTime.Parse(details[0]);
				// 詳細
				var detail = details[1];
				// 場所
				var basyo = Regex.Match(detail, @"\d+回(?<basyo>.+)\d+日目").Groups["basyo"].Value;
				// ｸﾗｽ
				var clas = details[2];

				// *****
				// ﾚｰｽ名を取得
				var title = raceparser.GetElementsByClassName("mainrace_data fc").SelectMany(x => x.GetElementsByTagName("h1")).First().GetInnerHtml().Split("<")[0];

				// *****
				// 各行の処理
				foreach (var row in racetable.Rows.Skip(1))
				{
					var dic = new Dictionary<string, string>();

					// *****
					// ﾍｯﾀﾞ情報を挿入
					dic["ﾚｰｽID"] = raceid;
					dic["ﾚｰｽ名"] = title;
					dic["開催日"] = date.ToString("yyyy/MM/dd");
					dic["開催日数"] = date.ToTotalDays().Str();
					dic["開催場所"] = basyo.Replace("1", "");
					dic["ﾗﾝｸ1"] = Getﾗﾝｸ1(dic["ﾚｰｽ名"], clas);
					dic["回り"] = mawari;
					dic["距離"] = kyori;
					dic["天候"] = tenki;
					dic["馬場"] = baba;
					dic["馬場状態"] = cond;

					// 着順
					dic["着順"] = row.Cells[0].GetInnerHtml().Split('(')[0];
					// 着順が数値ではない場合は出走取消
					if (!int.TryParse(dic["着順"], out int def)) break;

					// 枠番
					dic["枠番"] = row.Cells[1].GetInnerHtml();
					// 馬番
					dic["馬番"] = row.Cells[2].GetInnerHtml();
					// 馬名
					dic["馬名"] = row.Cells[3].GetHrefAttribute("title");
					// 馬ID
					dic["馬ID"] = row.Cells[3].GetHrefId();
					// 性
					dic["馬性"] = row.Cells[4].GetInnerHtml().Left(1);
					// 齢
					dic["馬齢"] = row.Cells[4].GetInnerHtml().Mid(1);
					// 斤量
					dic["斤量"] = row.Cells[5].GetInnerHtml();
					// 騎手
					dic["騎手名"] = row.Cells[6].GetHrefAttribute("title");
					// 騎手ID
					dic["騎手ID"] = row.Cells[6].GetHrefId();
					// ﾀｲﾑ
					dic["ﾀｲﾑ"] = row.Cells[7].GetInnerHtml();
					dic["ﾀｲﾑ変換"] = dic["ﾀｲﾑ"].Split(':').Run(x => x[0].GetSingle() * 60 + x[1].GetSingle()).Str();
					// 着差
					dic["着差"] = row.Cells[8].GetInnerHtml();
					// ﾀｲﾑ指数(有料)
					dic["ﾀｲﾑ指数"] = row.Cells[9].GetInnerHtml().Replace("\n", "");
					// [10]タイム指数M [11]スタート指数 [12]追走指数 [13]上がり指数 は有料列のためスキップ
					// 通過
					dic["通過"] = row.Cells[14].GetInnerHtml();
					// 上り
					dic["上り"] = GetAgari(dic["距離"], dic["馬場"], dic["回り"] == "障", row.Cells[15].GetInnerHtml());
					// 単勝
					dic["単勝"] = row.Cells[16].GetInnerHtml();
					// 人気
					dic["人気"] = row.Cells[17].GetInnerHtml();
					// 体重
					dic["体重"] = row.Cells[18].GetInnerHtml().Split('(')[0].GetSingle().ToString();
					dic["増減"] = row.Cells[18].GetTryCatch(s => s.Split('(')[1].Split(')')[0]);
					// 備考(有料)
					// 文字の後ろに閉じていない空の div があり、GetInnerHtml だと div の中身（空）を返す
					dic["備考"] = row.Cells[21].TextContent.Trim();
					// 調教場所
					dic["調教場所"] = row.Cells[22].GetInnerHtml().Split('[')[1].Split(']')[0];
					// 調教師名
					dic["調教師名"] = row.Cells[22].GetHrefAttribute("title");
					// 調教師ID
					dic["調教師ID"] = row.Cells[22].GetHrefId();
					// 馬主名
					dic["馬主名"] = row.Cells[23].GetHrefAttribute("title");
					// 馬主ID
					dic["馬主ID"] = row.Cells[23].GetHrefId();
					// 賞金
					dic["賞金"] = $"{row.Cells[24].GetInnerHtml().Replace(",", "").GetSingle()}";

					arr.Add(dic);
				}

				if (arr.Any()) arr.ForEach(x =>
				{
					x["ﾗﾝｸ1"] += x["回り"] == "障" ? "障" : arr.Average(y => y["馬齢"].GetSingle()) <= 3 ? "ク" : "古";
					x["ﾗﾝｸ2"] = Getﾗﾝｸ2(x["ﾗﾝｸ1"]);
				});
			}

			return arr;
		}

		public static string GetAgari(string 距離, string 馬場, bool 障害, string 上り)
		{
			var nobo = 上り.GetDouble();

			return 障害
				? nobo.Divide(0.36 + 距離.GetDouble().Multiply(1.5).Divide(100000)).ToString()
				: 馬場 == "芝"
				? nobo.Divide(0.94 + 距離.GetDouble().Divide(20000)).ToString()
				: nobo.Divide(1.01 + 距離.GetDouble().Divide(20000)).ToString();
		}

		public static async Task<List<Dictionary<string, string>>> GetOikiris(string raceid)
		{
			var arr = new List<Dictionary<string, string>>();

			var url = $"https://race.netkeiba.com/race/oikiri.html?race_id={raceid}&type=2&rf=shutuba_submenu";

			using (var raceparser = await AppUtil.GetDocument(true, url))
			{
				if (raceparser.GetElementById("All_Oikiri_Table") is IHtmlTableElement table)
				{
					for (var i = 1; i < table.Rows.Length; i++)
					{
						var baseIndex = 5;
						var row = table.Rows[i];
						var dic = new Dictionary<string, string>();

						dic["ﾚｰｽID"] = raceid;
						// 枠番
						dic["枠番"] = row.Cells[0].GetInnerHtml();
						// 馬番
						dic["馬番"] = row.Cells[1].GetInnerHtml();
						// 馬ID
						dic["馬ID"] = row.Cells[3].GetHrefId();

						if (row.Cells.Length < 6)
						{
							i += 1;
							row = table.Rows[i];
							baseIndex = 1;
						}

						// 追切場所
						// 一番時計の馬は span の印が付き、GetInnerHtml だとコース名でなく印を返す
						dic["コース"] = row.Cells[baseIndex + 0].GetOwnText();
						// 追切馬場
						dic["馬場"] = row.Cells[baseIndex + 1].GetInnerHtml();
						// 追切騎手
						dic["乗り役"] = row.Cells[baseIndex + 2].GetInnerHtml();
						var li = row.Cells[baseIndex + 3].GetElementsByTagName("li").Select(x => x.InnerHtml.Split('<')[0]).ToArray();
						// 追切時間
						dic["時間1"] = li[0];
						dic["時間2"] = li[1];
						dic["時間3"] = li[2];
						dic["時間4"] = li[3];
						dic["時間5"] = li[4];
						var cl = row.Cells[baseIndex + 3].GetElementsByTagName("li").Select(x => x.GetAttribute("class") ?? "").ToArray();
						dic["時間評価1"] = cl[0];
						dic["時間評価2"] = cl[1];
						dic["時間評価3"] = cl[2];
						dic["時間評価4"] = cl[3];
						dic["時間評価5"] = cl[4];
						// 追切強さ
						dic["脚色"] = row.Cells[baseIndex + 5].GetInnerHtml();
						// 追切一言
						dic["一言"] = row.Cells[baseIndex + 6].GetInnerHtml();
						// 追切評価
						dic["評価"] = row.Cells[baseIndex + 7].GetInnerHtml();

						arr.Add(dic);
					}
				}
				// 追切の無いﾚｰｽでも表は無いため、ﾌﾟﾚﾐｱﾑ誘導があるときだけ止める
				else if (raceparser.GetElementsByClassName("Premium_Regist_Btn").Any())
				{
					throw new InvalidOperationException($"追切が取得できません。netkeibaにﾛｸﾞｲﾝできていないか、ﾌﾟﾚﾐｱﾑ会員ではない可能性があります。raceid:{raceid}");
				}
			}

			return arr;
		}

		public static async Task<List<Dictionary<string, string>>> GetRaceShutubas(string raceid)
		{
			var arr = new List<Dictionary<string, string>>();
			var odds = await GetOdds(raceid, 1);
			var place = await GetOdds(raceid, 2);

			var raceurl = $"https://race.netkeiba.com/race/shutuba.html?race_id={raceid}";

			using (var raceparser = await AppUtil.GetDocument(false, raceurl))
			{
				var racetable = raceparser.GetElementsByClassName("Shutuba_Table RaceTable01 ShutubaTable").FirstOrDefault() as IHtmlTableElement;

				if (racetable == null) return arr;

				// *****
				// ﾚｰｽﾃﾞｰﾀを取得する
				var racedata01 = raceparser.GetElementsByClassName("RaceData01").First();

				// 「ダ1200m」を取得
				var babakyori = racedata01.GetElementsByTagName("span").First().GetInnerHtml().Trim();

				// 1文字目(ダ or 芝 or 障)
				var left = babakyori.Left(1);
				// 2文字目(左 or 右)。障害ﾚｰｽは"障"
				var mawari = left == "障" ? "障" : Regex.Match(racedata01.InnerHtml, @"\((?<x>.+)\)").Groups["x"].Value.Split("&nbsp;")[0].Trim();
				// 距離
				var kyori = Regex.Match(babakyori, @"\d+").Value;
				// 天候
				var tenki = Regex.Match(racedata01.InnerHtml, @"天候:(?<x>[^\<]+)").Groups["x"].Value.Split("&nbsp;")[0].Trim();
				// 馬場(芝 or ダート)
				var baba = left == "ダ" ? "ダート" : "芝";
				// 馬場状態
				var cond = ParseTrackCondition(raceparser);
				// 表記が変わって読めなくなっても予想は続くので、気付けるように残す
				if (cond.Length == 0) MessageService.Debug($"ﾚｰｽID：{raceid} の出馬表に馬場状態がありません。");
				// 発走時刻(「15:40発走」)
				var start = Regex.Match(racedata01.InnerHtml, @"(?<x>\d{1,2}:\d{2})発走").Groups["x"].Value;

				// *****
				// 「根岸ステークス(G3) 出馬表 | 2024年1月28日 東京11R レース情報(JRA) - netkeiba.com」この部分を取得して分類する
				var details = raceparser.GetElementsByTagName("title").First().GetInnerHtml();
				// 開催日
				var date = DateTime.Parse(Regex.Match(details, @"\d+年\d+月\d+日").Value);
				// 場所
				var basyo = Regex.Match(details, @"日 (?<basyo>[^\d]+)\d+R").Groups["basyo"].Value;
				// ｸﾗｽ
				var clas = raceparser.GetElementsByClassName("RaceData02").SelectMany(x => x.GetElementsByTagName("span")).Skip(4).First().GetInnerHtml();
				//優勝賞金
				var prise = raceparser.GetElementsByClassName("RaceData02").SelectMany(x => x.GetElementsByTagName("span")).Skip(8).First().GetInnerHtml()
					.Split(':')[1]
					.Replace("万円", "")
					.Split(',')
					.Sum(x => float.Parse(x.Trim()));

				// *****
				// ﾚｰｽ名を取得
				var title = details.Split(" 出馬表")[0];

				// *****
				// 各行の処理
				foreach (var row in racetable.Rows.Skip(2))
				{
					var dic = new Dictionary<string, string>();

					// *****
					// ﾍｯﾀﾞ情報を挿入
					dic["ﾚｰｽID"] = raceid;
					dic["ﾚｰｽ名"] = title;
					dic["優勝賞金"] = prise.Str();
					dic["開催日"] = date.ToString("yyyy/MM/dd");
					dic["開催日数"] = date.ToTotalDays().Str();
					// t_orig_h の列ではない。予想時のオッズを発走前だけ残すのに使う
					dic["発走"] = start;
					dic["開催場所"] = basyo.Replace("1", "");
					dic["ﾗﾝｸ1"] = Getﾗﾝｸ1(dic["ﾚｰｽ名"], clas);
					dic["回り"] = title.Contains("障害") ? "障" : mawari;
					dic["距離"] = kyori;
					dic["天候"] = tenki;
					dic["馬場"] = baba;
					dic["馬場状態"] = cond;

					dic["着順"] = "0";

					// 枠番
					dic["枠番"] = row.Cells[0].GetInnerHtml();
					// 馬番
					dic["馬番"] = row.Cells[1].GetInnerHtml();

					// 馬名
					dic["馬名"] = row.Cells[3].GetHrefAttribute("title");
					// 馬ID
					dic["馬ID"] = row.Cells[3].GetHrefId();
					// 性
					dic["馬性"] = row.Cells[4].GetInnerHtml().Left(1);
					// 齢
					dic["馬齢"] = row.Cells[4].GetInnerHtml().Mid(1);
					// 斤量
					dic["斤量"] = row.Cells[5].GetInnerHtml();
					// 騎手
					dic["騎手名"] = row.Cells[6].GetHrefAttribute("title");
					// 騎手ID
					dic["騎手ID"] = row.Cells[6].GetHrefId();
					// ﾀｲﾑ(なし)
					dic["ﾀｲﾑ"] = "0:00.0";
					dic["ﾀｲﾑ変換"] = dic["ﾀｲﾑ"].Str().Split(':').Run(x => x[0].GetSingle() * 60 + x[1].GetSingle()).Str();

					// 着差(なし)
					dic["着差"] = "0";
					// ﾀｲﾑ指数(有料)
					dic["ﾀｲﾑ指数"] = "0";
					// 通過(なし)
					dic["通過"] = "0";
					// 上り(なし)
					dic["上り"] = "0";
					// 単勝(APIから取得)
					dic["単勝"] = odds.GetValueOrDefault(dic["馬番"].Int32().ToString("D2"))?.ElementAtOrDefault(0) ?? "0";
					// t_orig_d の列ではない。予想時のオッズとして t_odds に残す
					var fuku = place.GetValueOrDefault(dic["馬番"].Int32().ToString("D2"));
					dic["複勝下限"] = fuku?.ElementAtOrDefault(0) ?? "0";
					dic["複勝上限"] = fuku?.ElementAtOrDefault(1) ?? "0";
					// 人気(スクレイピングじゃ取れないらしい)
					dic["人気"] = "0";
					// 体重
					dic["体重"] = row.Cells[8].GetInnerHtml().Split('<')[0].Replace("\r\n", "").Trim();
					// 増減
					dic["増減"] = row.Cells[8].GetElementsByTagName("small").Select(x => Regex.Match(x.GetInnerHtml(), @"\((?<x>.+)\)").Groups["x"].Value).FirstOrDefault() ?? "0";
					// 備考(有料)
					dic["備考"] = "";
					// 調教場所
					dic["調教場所"] = row.Cells[7].GetElementsByTagName("span").First().GetInnerHtml() == "栗東" ? "西" : "東";
					// 調教師名
					dic["調教師名"] = row.Cells[7].GetHrefAttribute("title");
					// 調教師ID
					dic["調教師ID"] = row.Cells[7].GetHrefId();

					// 馬主情報の枠だけ用意する
					dic["馬主名"] = string.Empty;
					dic["馬主ID"] = string.Empty;
					// 賞金
					dic["賞金"] = "0";

					arr.Add(dic);
				}

				if (arr.Any()) arr.ForEach(x =>
				{
					x["ﾗﾝｸ1"] += x["回り"].Str() == "障" ? "障" : arr.Average(y => y["馬齢"].GetSingle()) <= 3 ? "ク" : "古";
					x["ﾗﾝｸ2"] = Getﾗﾝｸ2(x["ﾗﾝｸ1"]);
				});
			}

			return arr;
		}

		private static string Getﾗﾝｸ1(string ﾚｰｽ名, string ｸﾗｽ)
		{
			Dictionary<string, string> ﾗﾝｸ1 = new()
			{
				{ "GIII", "G3" },
				{ "GII", "G2" },
				{ "GI", "G1" },
				{ "G1)", "G1" },
				{ "G2)", "G2" },
				{ "G3)", "G3" },
				{ "(G)", "オープン" },
				{ "(L)", "オープン" },
				{ "オープン", "オープン" },
				{ "３勝クラス", "勝3" },
				{ "3勝クラス", "勝3" },
				{ "(3勝)", "勝3" },
				{ "1600万下", "勝3" },
				{ "２勝クラス", "勝2" },
				{ "2勝クラス", "勝2" },
				{ "1000万下", "勝2" },
				{ "１勝クラス", "勝1" },
				{ "1勝クラス", "勝1" },
				{ "500万下", "勝1" },
				{ "未勝利", "未勝利" },
				{ "新馬", "新馬" },
				{ "OP", "オープン" },
			};

			string[] ﾗﾝｸ = new[]
			{
				"GIII", "GII", "GI", "G1)", "G2)", "G3)", "(G)", "(L)", "オープン", "３勝クラス", "3勝クラス", "(3勝)", "1600万下", "２勝クラス", "2勝クラス", "1000万下", "１勝クラス", "1勝クラス", "500万下", "未勝利", "新馬", "OP"
			};

			return ﾗﾝｸ1[ﾗﾝｸ.FirstOrDefault(ﾚｰｽ名.Contains) ?? ﾗﾝｸ.FirstOrDefault(ｸﾗｽ.Contains) ?? string.Empty];
		}

		private static string Getﾗﾝｸ2(string ﾗﾝｸ1)
		{
			Dictionary<string, string> ﾗﾝｸ2 = new()
			{
				{ "勝1ク", "勝ク" },
				{ "勝1古", "勝古" },
				{ "勝2ク", "勝ク" },
				{ "勝2古", "勝古" },
				{ "勝3古", "勝古" },
				{ "G1ク", "オク" },
				{ "G1古", "オ古" },
				{ "G1障", "オ障" },
				{ "G2ク", "オク" },
				{ "G2古", "オ古" },
				{ "G2障", "オ障" },
				{ "G3ク", "オク" },
				{ "G3古", "オ古" },
				{ "G3障", "オ障" },
				{ "オープンク", "オク" },
				{ "オープン古", "オ古" },
				{ "オープン障", "オ障" },
				{ "新馬ク", "新馬" },
				{ "未勝利ク", "未勝利ク" },
				{ "未勝利障", "未勝利障" },
			};
			return ﾗﾝｸ2[ﾗﾝｸ1];
		}

		public static async Task<List<Dictionary<string, string>>> GetTyakujun(string raceid)
		{
			var arr = new List<Dictionary<string, string>>();

			var url = $"https://race.netkeiba.com/race/result.html?race_id={raceid}";

			using (var raceparser = await AppUtil.GetDocument(false, url))
			{
				if (raceparser.GetElementsByClassName("RaceTable01 RaceCommon_Table ResultRefund Table_Show_All").FirstOrDefault() is IHtmlTableElement table)
				{
					foreach (var row in table.Rows.Skip(1))
					{
						var dic = new Dictionary<string, string>();

						// 枠番
						dic["枠番"] = row.Cells[1].GetInnerHtml();
						// 馬番
						dic["馬番"] = row.Cells[2].GetInnerHtml();
						// 着順
						dic["着順"] = row.Cells[0].GetInnerHtml();

						arr.Add(dic);
					}
				}
			}

			return arr;
		}

		private static string ReplaceJapanesePrice(string input)
		{
			decimal ToDecimal(Group g) => g.Success ? decimal.Parse(g.Value) : 0;

			var clean = Regex.Replace(input.Replace(",", ""), @"<[^>]*>|(?:(?<oku>\d+)億)?(?<man>\d+(?:\.\d+)?)万|(?<oku>\d+)億",
				m => m.Value.StartsWith("<")
					? ""
					: ((long)(ToDecimal(m.Groups["oku"]) * 100000000 + ToDecimal(m.Groups["man"]) * 10000)).ToString()
			);
			return clean;
		}

		public static long CalculateSeri(string input)
		{
			var clean = ReplaceJapanesePrice(input);

			var match = Regex.Match(clean, @"(\d+)円");
			return match.Success
				? long.Parse(match.Groups[1].Value)
				: 0;
		}

		public static async Task<Dictionary<string, string>> GetUmaInfo(string uma, string name)
		{

			var dic = new Dictionary<string, string>();

			dic["馬ID"] = uma;
			dic["馬名"] = name;

			async Task<IHtmlDocument> GetTableDocument(string url, params string[] classnames)
			{
				for (var i = 0; i < 3; i++)
				{
					if (0 < i) await Task.Delay(10000);

					var doc = await AppUtil.GetDocument(false, url);
					if (classnames.Any(x => doc.GetElementsByClassName(x).FirstOrDefault() is IHtmlTableElement)) return doc;
					doc.Dispose();
				}
				throw new InvalidOperationException($"ﾃｰﾌﾞﾙが取得できません。ﾍﾟｰｼﾞ構造の変更、ﾒﾝﾃﾅﾝｽ中、または馬IDが誤っている可能性があります。url:{url}");
			}

			async Task SetKetto()
			{
				var url = $"https://db.netkeiba.com/horse/ped/{uma}/";

				using (var ped = await GetTableDocument(url, "blood_table detail"))
				{
					IElement[] GetRowSpan(IHtmlTableElement table, int i) => table.GetElementsByTagName("td").Where(x => x.GetAttribute("rowspan").GetInt32() == i).ToArray();

					var table = (IHtmlTableElement)ped.GetElementsByClassName("blood_table detail").First();
					Func<IElement[], int, string> func = (tags, i) => tags.ElementAtOrDefault(i)?.GetHrefId() ?? string.Empty;

					var rowspan16 = GetRowSpan(table, 16);
					var f = func(rowspan16, 0);
					var rowspan08 = GetRowSpan(table, 8);
					var mf = func(rowspan08, 2);

					dic["父ID"] = f;
					dic["母父ID"] = mf;
				}
			}
			await SetKetto();

			long CalculatePrice(string input)
			{
				var clean = ReplaceJapanesePrice(input);

				var match = Regex.Match(clean, @"(\d+)[円]?[/:：／\s]+(\d+)口");
				return match.Success
					? long.Parse(match.Groups[1].Value) * long.Parse(match.Groups[2].Value)
					: 0;
			}

			async Task SetUmaInfo()
			{
				var url = $"https://db.netkeiba.com/horse/{uma}/";
				var classnames = Arr("db_prof_table ", "db_prof_table no_OwnerUnit");

				using (var ped = await GetTableDocument(url, classnames))
				{
					dic["生年月日"] = string.Empty;
					dic["調教師ID"] = string.Empty;
					dic["調教師名"] = string.Empty;
					dic["馬主ID"] = string.Empty;
					dic["馬主名"] = string.Empty;
					dic["生産者ID"] = string.Empty;
					dic["生産者名"] = string.Empty;
					dic["セリ取引価格"] = string.Empty;
					dic["募集情報"] = string.Empty;

					if (string.IsNullOrEmpty(name))
					{
						dic["馬名"] = ped.GetElementsByClassName("horse_title").First().GetElementsByTagName("h1").First().GetInnerHtml();
					}

					foreach (var classname in classnames)
					{
						string GetId(IHtmlTableRowElement r) => !string.IsNullOrEmpty(r.Cells[1].GetHrefAttribute("href"))
							? r.Cells[1].GetHrefId()
							: r.Cells[1].GetInnerHtml();
						string GetName(IHtmlTableRowElement r) => !string.IsNullOrEmpty(r.Cells[1].GetHrefAttribute("href"))
							? r.Cells[1].GetHrefAttribute("title")
							: r.Cells[1].GetInnerHtml();

						if (ped.GetElementsByClassName(classname).FirstOrDefault() is IHtmlTableElement table)
						{
							foreach (var r in table.Rows)
							{
								switch (r.Cells[0].GetInnerHtml())
								{
									case "生年月日":
										dic["生年月日"] = r.Cells[1].GetInnerHtml().Run(x => x.Contains("月") ? x : $"{x}06月15日").Date().ToString("yyyy/MM/dd");
										break;
									case "調教師":
										dic["調教師ID"] = GetId(r);
										dic["調教師名"] = GetName(r);
										break;
									case "馬主":
										dic["馬主ID"] = GetId(r);
										dic["馬主名"] = GetName(r);
										break;
									case "生産者":
										dic["生産者ID"] = GetId(r);
										dic["生産者名"] = GetName(r);
										break;
									case "セリ取引価格":
										dic["セリ取引価格"] = CalculateSeri(r.Cells[1].InnerHtml).Str();
										break;
									case "募集情報":
										dic["募集情報"] = CalculatePrice(r.Cells[1].GetHrefInnerHtml()).Str();
										break;
								}
							}
						}
					}
				}
			}
			await SetUmaInfo();

			return dic;
		}

		public static async Task<IEnumerable<string>> GetCurrentRaceIds(DateTime date)
		{
			// 7日あれば起点が非開催日でも翌週末の開催日に届く
			const int days = 7;

			for (var i = 0; i < days; i++)
			{
				var arr = await GetRaceIds(date.AddDays(i)).RunAsync(x => x.ToArray());
				if (arr.Any()) return arr;
			}
			throw new InvalidOperationException($"ﾚｰｽIDが取得できません。ﾍﾟｰｼﾞ構造の変更、ﾒﾝﾃﾅﾝｽ中、またはﾚｰｽ一覧が未公開の可能性があります。kaisai_date:{date:yyyyMMdd}-{date.AddDays(days - 1):yyyyMMdd}");
		}

		public static async Task<IEnumerable<string>> GetRaceIds(DateTime date)
		{
			var url = $"https://race.netkeiba.com/top/race_list_sub.html?kaisai_date={date.ToString("yyyyMMdd")}";

			using (var ped = await AppUtil.GetDocument(false, url))
			{
				return ped
					.GetElementsByTagName("a")
					.Select(x => x.GetAttribute("href"))
					.Select(x => Regex.Match(x ?? string.Empty, @"race_id=(?<x>[\d]+)"))
					.Where(x => x.Success && x.Groups["x"].Success)
					.Select(x => x.Groups["x"].Value)
					.Distinct();
			}
		}

		public static async Task<(string RaceId, DateTime StartTime)[]> GetRaceSchedules(DateTime date)
		{
			var url = $"https://race.netkeiba.com/top/race_list_sub.html?kaisai_date={date.ToString("yyyyMMdd")}";

			using (var ped = await AppUtil.GetDocument(false, url))
			{
				return ParseRaceSchedules(ped, date);
			}
		}

		public static (string RaceId, DateTime StartTime)[] ParseRaceSchedules(IParentNode doc, DateTime date)
		{
			return doc
				.QuerySelectorAll("li.RaceList_DataItem")
				.Select(li => (
					id: Regex.Match(li.QuerySelector("a[href*='race_id=']")?.GetAttribute("href") ?? string.Empty, @"race_id=(?<x>[\d]+)").Groups["x"].Value,
					time: li.QuerySelector(".RaceList_Itemtime")?.TextContent.Trim() ?? string.Empty
				))
				.Where(x => x.id != string.Empty && TimeSpan.TryParseExact(x.time, @"hh\:mm", null, out _))
				.Select(x => (x.id, date.Date + TimeSpan.ParseExact(x.time, @"hh\:mm", null)))
				.ToArray();
		}

		/// <summary>出馬表の馬場状態を、結果ページと同じ表記（良・稍重・重・不良）で返す。発表前などで要素が無ければ空文字</summary>
		public static string ParseTrackCondition(IParentNode doc)
		{
			// 芝は Item03、ダートは Item04 に入る
			var text = doc.QuerySelector(".RaceData01 .Item03, .RaceData01 .Item04")?.TextContent ?? string.Empty;
			var cond = text.Trim();
			return cond switch
			{
				"不" => "不良",
				"稍" => "稍重",
				_ => cond
			};
		}

		public static async Task<IEnumerable<string>> GetKaisaiDate(int year, int month)
		{
			var url = $"https://race.netkeiba.com/top/calendar.html?year={year}&month={month}";

			using (var ped = await AppUtil.GetDocument(false, url))
			{
				var arr = ped
					.GetElementsByTagName("a")
					.Select(x => x.GetAttribute("href"))
					.Select(x => Regex.Match(x ?? string.Empty, @"kaisai_date=(?<x>[\d]+)"))
					.Where(x => x.Success && x.Groups["x"].Success)
					.Select(x => x.Groups["x"].Value)
					.Distinct();

				return arr;
			}
		}
	}
}