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
	}
}