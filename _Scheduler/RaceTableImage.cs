using Netkeiba.Models;
using SkiaSharp;
using TBird.Core;

namespace Netkeiba.Scheduler
{
	public static class RaceTableImage
	{
		private const float FontSize = 18;
		private const float Padding = 8;

		// _Apps/App.xaml の S4ScoreLabel の DataTrigger と揃え、WPF と同じ見た目で上位馬を拾えるようにする
		private static readonly Dictionary<int, (SKColor Back, SKColor Fore)> RankColors = new()
		{
			{ 1, (SKColors.Red, SKColors.White) },
			{ 2, (SKColors.Blue, SKColors.White) },
			{ 3, (SKColors.Green, SKColors.White) },
			{ 4, (SKColors.MediumPurple, SKColors.White) },
			{ 5, (SKColors.Aqua, SKColors.White) },
			{ 6, (SKColors.Yellow, SKColors.Black) },
			{ 7, (SKColors.LightYellow, SKColors.Black) },
		};

		public static (string Header, byte[] Png) Create(RacePrediction[] predictions, PairPrediction[] pairs, DateTime? start)
		{
			var race = predictions[0].Detail.Race;
			var header = $"[{race.RaceId}] [{race.Place}] [R{race.RaceId.Right(2)}] [{race.Grade}] {race.CourseName}"
				+ (start != null ? $" 発走 {start:HH:mm}" : string.Empty)
				+ $" 予想 {DateTime.Now:HH:mm}"
				+ $" {RacePrediction.GetValueBetText(predictions, AppSetting.Instance.ValueLine)}";

			(string, int) Text(string x) => (x, 0);
			(string, int) Prob(RaceScore x) => (float.IsNaN(x.Score) ? "-" : $"{x.Score * 100:F1}%", x.Rank);
			(string, int) Num(float x, string format) => (float.IsNaN(x) ? "-" : x.ToString(format), 0);

			var rows = predictions
				.Select(x => new[]
				{
					Text(x.Detail.Wakuban.ToString()),
					Text(x.Detail.Umaban.ToString()),
					Text(x.Name),
					Prob(x.Win),
					Prob(x.Top2),
					Prob(x.Top3),
					Text(float.IsNaN(x.OutRate) ? "-" : $"{x.OutRate * 100:F1}%"),
					Num(x.Detail.Odds, "F1"),
					float.IsNaN(x.EV.Score) ? Text("-") : ($"{x.EV.Score:F2}", x.EV.Rank),
					Num(x.PlaceBreakEven, "F2"),
					float.IsNaN(x.Value.Score) ? Text("-") : ($"{x.Value.Score:F2}", x.Value.Rank),
				})
				.Prepend(new[] { "枠", "馬番", "馬名", "勝率", "2着内", "3着内", "圏外率", "単勝", "EV", "複勝分岐", "割安度" }.Select(Text).ToArray())
				.ToArray();
			var grays = predictions.Select(x => x.IsAvoid).Prepend(false).ToArray();

			var (bets, message) = RacePrediction.GetPairBets(pairs, AppSetting.Instance.PairValueLine);
			var pairRows = bets.Length == 0
				? [[Text(message)]]
				: bets
					.Select(x => new[] { x.Name, $"{x.Odds:F1}", $"{x.Rate * 100:F1}%", $"{x.Value:F2}" })
					.Prepend(["馬連", "オッズ", "当たる確率", "割安度"])
					.Select(x => x.Select(Text).ToArray())
					.ToArray();

			using var typeface = SKTypeface.FromFamilyName("Meiryo");
			using var boldTypeface = SKTypeface.FromFamilyName("Meiryo", SKFontStyle.Bold);
			using var font = new SKFont(typeface, FontSize);
			using var boldFont = new SKFont(boldTypeface, FontSize);
			using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
			using var grayPaint = new SKPaint { Color = SKColors.Gray, IsAntialias = true };
			using var line = new SKPaint { Color = SKColors.LightGray, StrokeWidth = 1 };

			float[] GetWidths((string, int)[][] table) => Enumerable.Range(0, table[0].Length).Select(c => table.Max(r => boldFont.MeasureText(r[c].Item1)) + Padding * 2).ToArray();
			var rowHeight = FontSize * 1.6f;
			var width = new[] { GetWidths(rows).Sum(), GetWidths(pairRows).Sum(), font.MeasureText(header) + Padding * 2 }.Max();
			// 見出しの 1 行と、2 つの表の間の 1 行を足す
			var height = rowHeight * (rows.Length + pairRows.Length + 2);

			using var surface = SKSurface.Create(new SKImageInfo((int)Math.Ceiling(width), (int)Math.Ceiling(height)));
			var canvas = surface.Canvas;
			canvas.Clear(SKColors.White);

			var baseline = rowHeight / 2 + FontSize / 2.5f;
			canvas.DrawText(header, Padding, baseline, SKTextAlign.Left, font, paint);

			void DrawTable((string, int)[][] table, bool[] grays, float top)
			{
				var widths = GetWidths(table);
				for (var r = 0; r < table.Length; r++)
				{
					var y = top + rowHeight * r;
					canvas.DrawLine(0, y, width, y, line);

					var x = 0f;
					for (var c = 0; c < table[r].Length; c++)
					{
						var (text, rank) = table[r][c];
						if (RankColors.TryGetValue(rank, out var color))
						{
							using var fill = new SKPaint { Color = color.Back };
							using var fore = new SKPaint { Color = color.Fore, IsAntialias = true };
							// 行の上端に引いた罫線を塗り潰さないよう 1px 下げる
							canvas.DrawRect(x, y + 1, widths[c], rowHeight - 1, fill);
							canvas.DrawText(text, x + Padding, y + baseline, SKTextAlign.Left, boldFont, fore);
						}
						else
						{
							canvas.DrawText(text, x + Padding, y + baseline, SKTextAlign.Left, font, grays[r] ? grayPaint : paint);
						}
						x += widths[c];
					}
				}
			}
			DrawTable(rows, grays, rowHeight);
			DrawTable(pairRows, new bool[pairRows.Length], rowHeight * (rows.Length + 2));

			using var image = surface.Snapshot();
			using var data = image.Encode(SKEncodedImageFormat.Png, 100);
			return (header, data.ToArray());
		}
	}
}
