using TBird.Core;

namespace Netkeiba
{
	public class AppSetting : JsonBase<AppSetting>
	{
		public static AppSetting Instance { get; } = new AppSetting();

		public AppSetting(string path) : base(path)
		{
			if (!Load())
			{
				NetkeibaResult = "result";
			}
		}

		public AppSetting() : this(PathSetting.GetPath(@"lib\app-setting.json"))
		{

		}

		public string NetkeibaId
		{
			get => GetProperty(_NetkeibaId);
			set => SetProperty(ref _NetkeibaId, value);
		}
		private string _NetkeibaId = string.Empty;

		public string NetkeibaPassword
		{
			get => GetProperty(_NetkeibaPassword);
			set => SetProperty(ref _NetkeibaPassword, value);
		}
		private string _NetkeibaPassword = string.Empty;

		public string NetkeibaResult
		{
			get => GetProperty(_NetkeibaResult);
			set => SetProperty(ref _NetkeibaResult, value);
		}
		private string _NetkeibaResult = string.Empty;

		public string DiscordWebhookUrl
		{
			get => GetProperty(_DiscordWebhookUrl);
			set => SetProperty(ref _DiscordWebhookUrl, value);
		}
		private string _DiscordWebhookUrl = string.Empty;

		/// <summary>割安買いの線（割安度 1 位がこの値以上のレースだけ買う）</summary>
		/// <remarks>1.27 は 2020〜2022 年の全馬の割安度の上位約 13%（seed 1〜3 の 3 本の平均で、勝率と予想した確定の勝率をレース内で合計 1 に直した割安度で引いた値）。モデルの本数や seed、特徴量を変えると割安度の分布が変わるので、線を見直す</remarks>
		public double ValueLine
		{
			get => GetProperty(_ValueLine);
			set => SetProperty(ref _ValueLine, value);
		}
		// 項目の無い json を読んだときも既定値が残るよう、コンストラクターでなくここに置く
		private double _ValueLine = 1.27;

		/// <summary>圏外の線（圏外率がこの値を超える馬をグレーにする）</summary>
		public double OutRateLine
		{
			get => GetProperty(_OutRateLine);
			set => SetProperty(ref _OutRateLine, value);
		}
		private double _OutRateLine = 0.95;

		/// <summary>割高の線（割安度がこの値を下回る馬をグレーにする）</summary>
		/// <remarks>0.87 は 2020〜2022 年の全馬の割安度の下から約 1/3 の境目（seed 1〜3 の 3 本の平均で、勝率と予想した確定の勝率をレース内で合計 1 に直した割安度で引いた値）。モデルの本数や seed、特徴量を変えると割安度の分布が変わるので、線を見直す</remarks>
		public double OverpricedLine
		{
			get => GetProperty(_OverpricedLine);
			set => SetProperty(ref _OverpricedLine, value);
		}
		private double _OverpricedLine = 0.87;
	}
}