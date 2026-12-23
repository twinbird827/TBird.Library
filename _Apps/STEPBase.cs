using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using TBird.Core;
using TBird.Wpf;

namespace Netkeiba
{
	public abstract class STEPBase : TBirdObject
	{
		protected STEPBase(MainViewModel vm)
		{
			VM = vm;
		}

		protected MainViewModel VM { get; }

		protected ProgressViewModel Progress => VM.Progress;

		public IRelayCommand CreateCommand()
		{
			return CreateCommand(ActionAsync);
		}

		/// <summary>処理の失敗をログと画面に出すコマンドを作る</summary>
		/// <remarks>RelayCommand に例外を渡すと、TimeoutException に包まれて何も出さずに捨てられる（#436）ので、渡す前に捕まえる</remarks>
		public static IRelayCommand CreateCommand(Func<object, Task> func) => RelayCommand.Create(async x =>
		{
			try
			{
				await func(x);
			}
			catch (Exception ex)
			{
				MessageService.Exception(ex);
				MessageService.Error(ex.Message);
			}
		});

		protected abstract Task ActionAsync(object dummy);
	}
}