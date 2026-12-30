using System;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using TBird.Core;

namespace Netkeiba.Models
{
	/// <summary>ValueHistory に流す 1 レース（障害を含む）</summary>
	public class ValueRace
	{
		public ValueRace(string raceId, DateTime date, string place, bool grass, string condition, int distance, double heads, bool jump, ValueRun[] runs)
		{
			RaceId = raceId;
			Date = date;
			Place = place;
			Grass = grass;
			Condition = condition;
			Distance = distance;
			Heads = heads;
			Jump = jump;
			// 研究の表と同じ行順にする（LightGBM の bagging は行順で結果が変わる）
			Runs = runs.OrderBy(x => x.Horse, StringComparer.Ordinal).ToArray();
			Targets = Runs.Where(x => x.Features != null).ToArray();
			Runs.ForEach(x => x.Race = this);
		}

		public string RaceId { get; }
		public DateTime Date { get; }
		public string Place { get; }
		public bool Grass { get; }
		public string Condition { get; }
		public int Distance { get; }
		public double Heads { get; }
		public bool Jump { get; }

		/// <summary>全出走馬</summary>
		public ValueRun[] Runs { get; }

		/// <summary>既存の特徴量（t_model の行）がある馬。頭数・順位・期待との差はこの馬だけで数える</summary>
		public ValueRun[] Targets { get; }

		/// <summary>今回の発走前オッズ</summary>
		/// <remarks>学習では ValueRun.Odds が確定オッズなので、そこから作ると先読みになる</remarks>
		public RaceOdds Odds { get; set; } = [];
	}

	/// <summary>ValueHistory に流す 1 頭の出走</summary>
	public class ValueRun
	{
		// 圏外の研究（netkeiba-outrate.md 8 節）で「不利があった走」とみなす備考の語
		private static readonly string[] TroubleWords = ["出遅れ", "出脚鈍い", "アオる", "不利", "接触", "ヨレ", "膨れる", "躓"];

		public ValueRace Race { get; internal set; } = null!;
		public string Horse { get; init; } = string.Empty;
		public string Jockey { get; init; } = string.Empty;
		public string Trainer { get; init; } = string.Empty;
		public string Owner { get; set; } = string.Empty;

		/// <summary>t_uma の馬主（出馬表には馬主が無いので、過去の走も無い馬に使う）</summary>
		public string UmaOwner { get; init; } = string.Empty;
		public string Breeder { get; init; } = string.Empty;
		public string Sire { get; init; } = string.Empty;
		public string DamSire { get; init; } = string.Empty;
		public int Umaban { get; init; }
		public double Finish { get; init; }

		/// <summary>単勝。t_orig_d の値なので、過去の走では確定オッズ</summary>
		public double Odds { get; init; } = double.NaN;
		public double Time { get; init; }
		public double Agari { get; init; }

		/// <summary>最初のコーナーの通過順</summary>
		public double FirstCorner { get; init; } = double.NaN;
		public double TimeIndex { get; init; } = double.NaN;
		public bool Trouble { get; init; }

		/// <summary>OptimizedHorseFeatures の学習列。t_model に行が無い馬は null</summary>
		public float[]? Features { get; set; }

		/// <summary>今回の市場の勝率（ValueHistory.GetMarket）</summary>
		/// <remarks>発走前オッズから作る。学習では Odds が確定オッズなので、Odds から作ると先読みになる</remarks>
		internal double Market { get; set; } = double.NaN;

		// ValueHistory が計算した途中の値
		internal float[] Added { get; set; } = [];
		internal double[] Conditions { get; set; } = [];
		internal ValueHistory.Keys Keys { get; set; }
		internal double Expected { get; set; } = double.NaN;
		internal double ExpectedTop3 { get; set; } = double.NaN;
		internal double[] Residuals { get; set; } = [];

		/// <param name="offset">馬ID の列の位置（SQLiteControlExtension.GetValueRaceSql の並び）</param>
		public static ValueRun Create(DbDataReader r, int offset, Func<string, string> intern)
		{
			var i = offset;
			string Text() => intern(r.GetValue(i++).Str());
			double Number() => r.IsDBNull(i) ? Skip() : r.GetDouble(i++);
			double Skip() { i++; return double.NaN; }

			var run = new ValueRun
			{
				Horse = Text(),
				Jockey = Text(),
				Trainer = Text(),
				Owner = Text(),
				UmaOwner = Text(),
				Breeder = Text(),
				Sire = Text(),
				DamSire = Text(),
				Umaban = (int)Number(),
				Finish = Number(),
				Odds = Number() is var odds && 0 < odds ? odds : double.NaN,
				Time = Number(),
				Agari = Number(),
				FirstCorner = Parse(r.GetValue(i++).Str().Split('-')[0]),
				TimeIndex = Parse(r.GetValue(i++).Str()),
				Trouble = r.GetValue(i++).Str().Run(x => TroubleWords.Any(x.Contains)),
			};
			if (i < r.FieldCount && !r.IsDBNull(i)) run.Features = OptimizedHorseFeatures.GetFeatures((byte[])r.GetValue(i));
			return run;
		}

		private static double Parse(string x) => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN;
	}
}
