using System.Text;
using System.Windows;
using TBird.Core;

namespace KoboDL
{
	public partial class App : Application
	{
		protected override void OnStartup(StartupEventArgs e)
		{
			// kobodl の stdout / stderr を ANSI コードページ (cp932) で読むため
			Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

			DispatcherUnhandledException += (_, args) =>
			{
				MessageService.Exception(args.Exception);
				// WpfMessageService.Exception はログだけでダイアログを出さない
				MessageService.Error(args.Exception.Message);
				args.Handled = true;
			};

			base.OnStartup(e);
		}
	}
}
