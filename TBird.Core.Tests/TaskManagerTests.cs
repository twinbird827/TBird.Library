using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TBird.Core.Tests
{
	public class TaskManagerTests
	{
		// #436: 処理の例外が中断とみなされて捨てられないことと、Dispose による中断では何も出ないことを固定する。

		private RecordingMessageService _service = null!;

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

		[TestCase(typeof(InvalidOperationException))]
		[TestCase(typeof(TimeoutException))]
		public async Task ReportsExceptionOnce(Type type)
		{
			var expected = (Exception)Activator.CreateInstance(type)!;
			Func<Task> func = async () =>
			{
				await Task.Yield();
				throw expected;
			};
			using var manager = new TaskManager();
			manager.Add(func);

			await manager.ExecuteAsync();

			Assert.That(_service.Exceptions, Is.EqualTo(new[] { expected }));
		}

		[Test]
		public async Task ReportsNothingWhenDisposed()
		{
			Func<Task> func = () => new TaskCompletionSource<bool>().Task;
			var manager = new TaskManager();
			manager.Add(func);

			var task = manager.ExecuteAsync();
			manager.Dispose();
			await task.WaitAsync(TimeSpan.FromSeconds(10));

			Assert.That(_service.Exceptions, Is.Empty);
		}
	}

	internal class RecordingMessageService : ConsoleMessageService
	{
		public ConcurrentQueue<Exception> Exceptions { get; } = new ConcurrentQueue<Exception>();

		public override void Exception(Exception exception, string callerMemberName = "", string callerFilePath = "", int callerLineNumber = 0)
		{
			Exceptions.Enqueue(exception);
		}
	}
}
