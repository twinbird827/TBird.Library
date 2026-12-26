using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using TBird.Core;

namespace TBird.Wpf.Tests
{
	[Apartment(ApartmentState.STA)]
	public class RelayCommandTests
	{
		// #453: 同期処理が例外を投げても、ｺﾏﾝﾄﾞが実行できない状態のまま残らないことを固定する。

		private RecordingMessageService _service = null!;

		[OneTimeSetUp]
		public void OneTimeSetUp()
		{
			// Application が無いと WpfUtil.OnUI が待ち続けてﾃｽﾄが止まる
			if (Application.Current == null) new Application();
		}

		[SetUp]
		public void SetUp()
		{
			MessageService.SetService(_service = new RecordingMessageService());
		}

		[TearDown]
		public void TearDown()
		{
			// 差し替え前のｻｰﾋﾞｽを取り出す手段が無いため、既定のｻｰﾋﾞｽを作り直して戻す
			MessageService.SetService(new ConsoleMessageService());
		}

		[Test]
		public void CanExecuteAgainAfterException()
		{
			var expected = new InvalidOperationException();
			var count = 0;
			Action<object> action = _ =>
			{
				count++;
				throw expected;
			};
			var command = RelayCommand.Create(action);

			command.Execute(null);

			Assert.That(command.CanExecute(null), Is.True);
			Assert.That(_service.Exceptions, Is.EqualTo(new[] { expected }));

			command.Execute(null);

			Assert.That(count, Is.EqualTo(2));
			Assert.That(_service.Exceptions, Is.EqualTo(new[] { expected, expected }));
		}

		[Test]
		public void CannotExecuteWhileExecuting()
		{
			IRelayCommand command = null!;
			bool? executing = null;
			Action<object> action = _ => executing = command.CanExecute(null);
			command = RelayCommand.Create(action);

			command.Execute(null);

			Assert.That(executing, Is.False);
			Assert.That(command.CanExecute(null), Is.True);
			Assert.That(_service.Exceptions, Is.Empty);
		}

		private class RecordingMessageService : ConsoleMessageService
		{
			public ConcurrentQueue<Exception> Exceptions { get; } = new ConcurrentQueue<Exception>();

			public override void Exception(Exception exception, string callerMemberName = "", string callerFilePath = "", int callerLineNumber = 0)
			{
				Exceptions.Enqueue(exception);
			}
		}
	}
}
