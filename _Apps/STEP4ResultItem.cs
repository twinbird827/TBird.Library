using Netkeiba.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TBird.Core;
using TBird.Wpf;

namespace Netkeiba
{
	public class STEP4ResultItem : BindableBase
	{
		public STEP4ResultItem(RacePrediction x)
		{
			Wakuban = x.Detail.Wakuban;
			Umaban = x.Detail.Umaban;
			Name = x.Name;
			Result = x.Result.Str();
			Win = x.Win;
			Top2 = x.Top2;
			Top3 = x.Top3;
			Odds = Format(x.Detail.Odds, "F1");
			EV = x.EV;
			PlaceBreakEven = Format(x.PlaceBreakEven, "F2");
			Value = x.Value;
			OutRate = Format(x.OutRate, "P1");
			IsAvoid = x.IsAvoid;
		}

		private static string Format(float x, string format) => float.IsNaN(x) ? "-" : x.ToString(format);

		public int Wakuban { get; set; }

		public int Umaban { get; set; }

		public string Name { get; set; }

		public string Result { get; set; }

		public RaceScore Win { get; set; }

		public RaceScore Top2 { get; set; }

		public RaceScore Top3 { get; set; }

		public string Odds { get; set; }

		public RaceScore EV { get; set; }

		public string PlaceBreakEven { get; set; }

		/// <summary>割安度</summary>
		public RaceScore Value { get; set; }

		/// <summary>圏外率</summary>
		public string OutRate { get; set; }

		/// <summary>行をグレーにするか</summary>
		public bool IsAvoid { get; set; }

	}
}
