using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TBird.Core.Tests
{
	public class IntervalTimerTests
	{
		// #436: 処理自身が投げた TimeoutException が、中断とみなされて捨てられないことを固定する。

		[Test]
		public void ReportsTimeoutExceptionOnce()
		{
			var service = new RecordingMessageService();
			var expected = new TimeoutException();
			IntervalTimer timer = null!;
			Func<Task> func = async () =>
			{
				await Task.Yield();
				timer.Stop();
				throw expected;
			};

			MessageService.SetService(service);
			try
			{
				using (timer = new IntervalTimer(func) { Interval = TimeSpan.FromMilliseconds(10) })
				{
					timer.Start();
					SpinWait.SpinUntil(() => !service.Exceptions.IsEmpty, TimeSpan.FromSeconds(10));
				}
			}
			finally
			{
				MessageService.SetService(new ConsoleMessageService());
			}

			Assert.That(service.Exceptions, Is.EqualTo(new[] { expected }));
		}
	}
}
