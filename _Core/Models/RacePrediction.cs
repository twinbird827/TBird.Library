using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TBird.Core;
using TBird.DB.SQLite;

namespace Netkeiba.Models
{
	public class RacePrediction : TBirdObject
	{
		private RacePrediction(RaceDetail detail)
		{
			Detail = detail;
		}

		public RaceDetail Detail { get; }

		/// <summary>割安度モデルの勝率（レース内で合計 1）と順位</summary>
		public RaceScore Win { get; } = new();

		/// <summary>2 着以内確率（p1 + P2）と順位</summary>
		public RaceScore Top2 { get; } = new();

		/// <summary>3 着以内確率（p1 + P2 + P3）と順位</summary>
		public RaceScore Top3 { get; } = new();

		/// <summary>EV = 勝率 × 単勝</summary>
		public RaceScore EV { get; } = new();

		/// <summary>割安度（勝率 ÷ 予想した確定時の市場の勝率。どちらもレース内で合計 1 に直した値）。Rank は割安買いの線以上の馬の中の順位（1 が割安買いで買う馬）で、線に届かない馬と障害レースは 0</summary>
		public RaceScore Value { get; } = new();

		/// <summary>複勝の期待値が 1 になるオッズ（1 / 3 着以内確率）</summary>
		public float PlaceBreakEven => 1f / Top3.Score;

		/// <summary>圏外率（4 着以下になる確率）</summary>
		public float OutRate => 1f - Top3.Score;

		/// <summary>グレーにする馬（圏外率が高いか割高で、買わない方がよい馬）か</summary>
		public bool IsAvoid { get; private set; }

		public int Result { get; set; }

		public string Name { get; set; } = string.Empty;

		// モデルと、そのモデルの区切り・回帰で作った集計は組で差し替える
		private static (LightGbmModel[] Models, LightGbmModel Drift, LightGbmModel[] PairModels, LightGbmModel PairDrift, ValueHistory History)? _current;

		/// <summary>モデルを読み、開催日 date のレースを予想するための過去の走を集計する</summary>
		public static async Task InitializeAsync(SQLiteControl conn, DateTime date)
		{
			// PreviousDataSets を書き換えている間は null にしておき、最後に代入する。予想は用意のインスタンスの比較で差し替わりに気づく
			_current = null;

			// 集計に時間がかかるので画面のスレッドで動かさない
			var current = await Task.Run(async () =>
			{
				var model = ValueModel.Load();
				var races = await conn.GetValueRacesAsync(date.AddDays(-ValueHistory.DefaultGapDays));
				LightGbmModel[] Create(string[] texts) => texts.Select(x => new LightGbmModel(x)).ToArray();
				return (Create(model.Models), new LightGbmModel(model.Drift), Create(model.PairModels), new LightGbmModel(model.PairDrift), new ValueHistory(races, ValueHistory.DefaultGapDays, model));
			});
			await PreviousDataSets.Initialize(conn, date.AddDays(-ValueHistory.DefaultGapDays));
			_current = current;
		}

		/// <returns>馬番順の 1 頭ごとの予想と、割安度の高い順の馬連の組の予想。馬連が 1 組でも取れないときと障害レースは、組の予想が空になる</returns>
		public static async Task<(RacePrediction[] Horses, PairPrediction[] Pairs)> PredictShutsubaAsync(string raceid)
		{
			if (_current is not { } current) throw new InvalidOperationException("予想の準備ができていません。");

			// WPF と scheduler が同じレースを同時に予想すると、片方が挿入した出馬表をもう片方が削除してしまう
			using (await LockPredictAsync())
			using (var conn = AppUtil.CreateSQLiteControl())
			{
				var getShutsuba = false;
				var isBeforeStart = false;
				Dictionary<string, string[]> place, quinella;

				MessageService.Debug($"ﾚｰｽID：{raceid} の出馬表データを取得します。");
				if (await conn.ExistsOrigAsync(raceid))
				{
					place = await NetkeibaGetter.GetOdds(raceid, 2);
					quinella = await NetkeibaGetter.GetOdds(raceid, 4);
				}
				else
				{
					var racearr = await NetkeibaGetter.GetRaceShutubas(raceid);
					// 馬の情報の取得は 1 分を超えることがあり、後で取ると単勝と時点がずれる
					quinella = await NetkeibaGetter.GetOdds(raceid, 4);
					var acquired = DateTime.Now;
					isBeforeStart = IsBeforeStart(racearr.FirstOrDefault(), acquired);
					// 枠順の確定前は馬番が空で重なる
					place = racearr.GroupBy(x => x["馬番"].Int32().ToString("D2")).ToDictionary(g => g.Key, g => new[] { g.First()["複勝下限"], g.First()["複勝上限"] });

					await conn.BeginTransaction();
					await conn.InsertShutsubaAsync(racearr);
					await conn.InsertOikiriAsync(raceid);
					// 発走 10 分前（scheduler の予想時刻）のオッズは予想後に消えるので、API から取った回だけ残す。
					// 発走後に開いたレースのオッズは確定オッズで、予想時のオッズの記録にならないので残さない
					if (isBeforeStart)
					{
						var odds = racearr
							.Select(x => (umaban: x["馬番"].Int32(), odds: x["単勝"].GetSingle(), placeLow: x["複勝下限"].GetSingle(), placeHigh: x["複勝上限"].GetSingle()))
							.Where(x => 0 < x.odds)
							.ToArray();
						await conn.InsertOddsAsync(raceid, odds, acquired);
						await conn.InsertOddsPointAsync(raceid, RaceOdds.Now, 4, quinella, acquired);
					}
					conn.Commit();
					getShutsuba = true;
					MessageService.Debug($"ﾚｰｽID：{raceid} の出馬表データが取得できました。");
				}

				try
				{
					MessageService.Debug($"ﾚｰｽID：{raceid} の出馬表データをデータベースから取得します。");
					var race = await conn.GetShutsubaRaceAsync(raceid).FirstOrDefaultAsync();
					if (race == null) return ([], []);

					var details = conn.GetRaceDetailsAsync(race).ToBlockingEnumerable().ToArray();
					var runners = GetRunners(details);
					var tcd = PreviousDataSets.GetTrackConditionDistances(race);

					MessageService.Debug($"ﾚｰｽID：{raceid} の出馬表データがデータベースから取得できました。");

					runners.ForEach(x => x.SetHistoricalData(PreviousDataSets.GetHorses(x), runners, tcd));

					MessageService.Debug($"ﾚｰｽID：{raceid} の関連情報を取得しました。");

					var features = runners.Select(x => x.ExtractFeatures(runners)).CalculateInRaces();
					var valueRace = await conn.GetValueRaceAsync(raceid, features.ToDictionary(x => x.Horse, x => OptimizedHorseFeatures.GetFeatures(x.Serialize())));
					valueRace.Odds = await conn.GetOddsPointsAsync(raceid);
					valueRace.Odds[(RaceOdds.Now, 1)] = valueRace.Targets.ToDictionary(x => x.Umaban, x => (x.Odds, double.NaN));
					valueRace.Odds[(RaceOdds.Now, 2)] = NetkeibaGetter.ParseNumbers(place);
					valueRace.Odds[(RaceOdds.Now, 4)] = NetkeibaGetter.ParseNumbers(quinella);
					var rows = current.History.GetFeatures(valueRace);
					if (!ReferenceEquals(_current?.History, current.History)) throw new InvalidOperationException($"日付が選び直されたため、ﾚｰｽID：{raceid} の予想を中止しました。");

					MessageService.Debug($"ﾚｰｽID：{raceid} の特徴量を作成しました。");

					// valueRace.Targets の順の値を、runners の順に並べ直す
					double[] ToRunners(double[] values)
					{
						var horses = valueRace.Targets.Zip(values).ToDictionary(x => x.First.Horse, x => x.Second);
						return runners.Select(x => horses[x.Horse]).ToArray();
					}
					var matrix = rows.SelectMany(x => x).ToArray();
					var scores = RacePredictionExtension.AverageScores(current.Models.Select(x => x.Predict(matrix, ValueHistory.Columns.Length)).ToArray());
					// 発走後のオッズはもう確定しているので、これから売れる分を割り引かない
					var drifts = new double[runners.Length];
					var markets = valueRace.Targets.Select(x => x.Market).ToArray();
					if (isBeforeStart)
					{
						drifts = current.Drift.Predict(ValueMarket.CreateDriftMatrix(matrix, markets, Enumerable.Range(0, markets.Length).ToArray()), ValueHistory.Columns.Length + 1);
					}
					var predictions = CalculatePrediction(details, ToRunners(scores), ToRunners(drifts), AppSetting.Instance.ValueLine, AppSetting.Instance.OutRateLine, AppSetting.Instance.OverpricedLine).ToArray();

					PairPrediction[] pairs = [];
					if (!IsHurdle(race))
					{
						var (rates, values) = RacePredictionExtension.GetValues(markets.Select(x => Math.Log(x)).ToArray(), scores, drifts, new int[markets.Length]);
						var pairRows = ValuePair.Create(current.History, valueRace, rates, values, matrix);
						if (0 < pairRows.Pairs.Length)
						{
							var pairScores = RacePredictionExtension.AverageScores(current.PairModels.Select(x => x.Predict(pairRows.Matrix, ValuePair.Columns.Length)).ToArray());
							var pairDrifts = isBeforeStart ? current.PairDrift.Predict(pairRows.Matrix, ValuePair.Columns.Length) : new double[pairScores.Length];
							pairs = CalculatePairs(valueRace, pairRows, pairScores, pairDrifts);
						}
					}

					MessageService.Debug($"ﾚｰｽID：{raceid} のスコアを計算しました。");

					if (race.RaceDate < DateTime.Now)
					{
						var tya = await NetkeibaGetter.GetTyakujun(race.RaceId);

						predictions.ForEach(p =>
						{
							p.Result = tya
								.Where(x => x["馬番"].Int32() == p.Detail.Umaban)
								.Select(x => x["着順"].Int32())
								.FirstOrDefault();
						});
					}

					foreach (var p in predictions)
					{
						p.Name = (await conn.ExecuteScalarAsync($"SELECT 馬名 FROM t_uma WHERE 馬ID = ?", SQLiteUtil.CreateParameter(DbType.String, p.Detail.Horse))).Str();
					}

					MessageService.Debug($"ﾚｰｽID：{raceid} の処理が完了しました。");

					return (predictions, pairs);
				}
				finally
				{
					if (getShutsuba)
					{
						await conn.BeginTransaction();
						await conn.DeleteOrigAsync(raceid);
						conn.Commit();
					}
				}
			}
		}

		/// <summary>出馬表の行（開催日・発走）から、now が発走前か。発走時刻が読めなければ false</summary>
		public static bool IsBeforeStart(Dictionary<string, string>? row, DateTime now)
		{
			if (row == null
				|| !DateTime.TryParseExact(row.GetValueOrDefault("開催日"), "yyyy/MM/dd", null, System.Globalization.DateTimeStyles.None, out var date)
				|| !TimeSpan.TryParseExact(row.GetValueOrDefault("発走"), @"h\:mm", null, out var time))
			{
				return false;
			}
			return now < date + time;
		}

		// 名前付き Mutex はスレッド所有で await を跨げず、ファイルロックはプロセスが落ちても OS が解放する
		public static async Task<FileStream> LockPredictAsync()
		{
			while (true)
			{
				try
				{
					return new FileStream(AppUtil.Sqlitepath + ".predict.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
				}
				catch (IOException)
				{
					await Task.Delay(1000);
				}
			}
		}

		/// <summary>単勝のある馬（取消などを除いた出走馬）を返す</summary>
		public static RaceDetail[] GetRunners(RaceDetail[] details)
		{
			var runners = details.Where(x => !float.IsNaN(x.Odds)).ToArray();
			if (0 < details.Length && runners.Length == 0) throw new InvalidOperationException("発売前で単勝オッズが無いため予想できません。");
			return runners;
		}

		/// <summary>割安度モデルの出力から全馬の予想を馬番順に返す。単勝の無い馬の値は欠損にする</summary>
		/// <param name="scores">GetRunners(details) の順の、割安度モデルの出力（市場の勝率の対数に足す値）</param>
		/// <param name="drifts">GetRunners(details) の順の、予想した確定までの変化 log(確定の勝率 ÷ 今回の市場の勝率)</param>
		/// <param name="line">割安買いの線</param>
		/// <param name="outRateLine">圏外の線</param>
		/// <param name="overpricedLine">割高の線</param>
		public static IEnumerable<RacePrediction> CalculatePrediction(RaceDetail[] details, double[] scores, double[] drifts, double line, double outRateLine, double overpricedLine)
		{
			var runners = GetRunners(details);
			var market = ValueHistory.GetMarket(runners.Select(x => (double)x.Odds));
			var (p1, values) = RacePredictionExtension.GetValues(market.Select(x => Math.Log(x)).ToArray(), scores, drifts, new int[market.Length]);
			var (p2, p3) = RacePredictionExtension.Harville(p1);

			var results = details
				.Select(detail =>
				{
					var x = new RacePrediction(detail);
					var i = Array.IndexOf(runners, detail);
					x.Win.Score = i < 0 ? float.NaN : (float)p1[i];
					x.Top2.Score = i < 0 ? float.NaN : (float)(p1[i] + p2[i]);
					x.Top3.Score = i < 0 ? float.NaN : (float)(p1[i] + p2[i] + p3[i]);
					x.EV.Score = x.Win.Score * detail.Odds;
					x.Value.Score = i < 0 ? float.NaN : (float)values[i];
					x.IsAvoid = 0 <= i && !IsHurdle(detail.Race) && (outRateLine < 1 - (p1[i] + p2[i] + p3[i]) || values[i] < overpricedLine);
					return x;
				})
				.ToArray();
			results.CalculateRank(x => x.Win);
			results.CalculateRank(x => x.Top2);
			results.CalculateRank(x => x.Top3);
			results.CalculateRank(x => x.EV);

			// 線の検証と同じ精度にするため、float に落とす前の値で比べる
			Enumerable.Range(0, runners.Length)
				.Where(i => line <= values[i] && !IsHurdle(runners[i].Race))
				.OrderByDescending(i => values[i])
				.ForEach((i, order) => results[Array.IndexOf(details, runners[i])].Value.Rank = order + 1);

			return results.OrderBy(x => x.Detail.Umaban);
		}

		/// <summary>割安買いの判定（買う馬の馬番・見送り・対象外）を見出しの文字で返す</summary>
		/// <param name="line">CalculatePrediction に渡した割安買いの線</param>
		public static string GetValueBetText(RacePrediction[] predictions, double line)
		{
			if (IsHurdle(predictions[0].Detail.Race)) return "割安買い 対象外（障害）";

			var buy = predictions.FirstOrDefault(x => x.Value.Rank == 1);
			return $"割安買い({line}以上) " + (buy == null ? "見送り" : $"{buy.Detail.Umaban}番");
		}

		/// <summary>組のモデルの出力から、組の予想を割安度の高い順に返す</summary>
		/// <param name="scores">rows.Pairs の順の、組のモデルの出力（馬連の市場の確率の対数に足す値）</param>
		/// <param name="drifts">rows.Pairs の順の、予想した確定までの変化 log(確定の市場の確率 ÷ 今回の市場の確率)</param>
		public static PairPrediction[] CalculatePairs(ValueRace race, ValuePair.Rows rows, double[] scores, double[] drifts)
		{
			var (rates, values) = RacePredictionExtension.GetValues(rows.Market.Select(x => Math.Log(x)).ToArray(), scores, drifts, new int[scores.Length]);
			return rows.Pairs
				.Select((x, i) => new PairPrediction(race.Targets[x.A].Umaban, race.Targets[x.B].Umaban, ValuePair.GetOdds(race, x, RaceOdds.Now), rates[i], values[i]))
				.OrderByDescending(x => x.Value)
				.ToArray();
		}

		/// <summary>馬連の割安買いで買う組（線以上の全部）と、買う組が無いときの文言（あれば空）を返す</summary>
		/// <param name="pairs">PredictShutsubaAsync が返した組の予想</param>
		public static (PairPrediction[] Bets, string Message) GetPairBets(PairPrediction[] pairs, double line)
		{
			var bets = pairs.Where(x => line <= x.Value).ToArray();
			return (bets, pairs.Length == 0 ? "馬連 対象外" : bets.Length == 0 ? "馬連 見送り" : string.Empty);
		}

		/// <summary>障害レースか</summary>
		/// <remarks>割安買い・圏外・割高の線はどれも障害を除いたレースで決めたので、障害では買いもグレーも付けない</remarks>
		private static bool IsHurdle(Race race) => race.Grade.ToString().EndsWith('障');
	}

	/// <summary>馬連 1 組の予想。A は B より馬番が小さく、Rate は当たる確率、Value は割安度（どちらの確率もレース内の組で合計 1 に直した値）</summary>
	public record PairPrediction(int A, int B, double Odds, double Rate, double Value)
	{
		public string Name => $"{A}-{B}";
	}

	public class RaceScore
	{
		public float Score { get; set; }

		public int Rank { get; set; }
	}
}
