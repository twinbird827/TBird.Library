using System;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TBird.Core.Tests
{
	public class TaskExtensionTimeoutTests
	{
		// #452: Timeout が完了を待たずに戻ると、時間切れのタイマーが破棄されて二度と発火しないため、時間切れが働くことを固定する。

		[Test]
		public async Task ThrowsTimeoutExceptionWhenTimeExceeded()
		{
			// 終わらない処理だと、時間切れが働かないときにテストが失敗せず止まる。
			var iar = Task.Delay(1500);

			await Assert.ThrowsAsync<TimeoutException>(() => TaskUtil.WaitAsync(iar, TimeSpan.FromMilliseconds(100)));
		}

		[Test]
		public async Task ReturnsResultWhenCompletedInTime()
		{
			var actual = await DelayAsync(50, 123).Timeout(TimeSpan.FromSeconds(10), null);

			Assert.That(actual, Is.EqualTo(123));
		}

		private static async Task<int> DelayAsync(int delay, int result)
		{
			await Task.Delay(delay);
			return result;
		}
	}
}
