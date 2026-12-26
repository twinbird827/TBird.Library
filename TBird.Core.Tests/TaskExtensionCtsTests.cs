using System;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TBird.Core.Tests
{
	public class TaskExtensionCtsTests
	{
		// #436: Cts が処理の例外を TimeoutException に包むと、呼び出し元が中断とみなして捨てるため、元の例外が届くことを固定する。

		[TestCase(typeof(InvalidOperationException))]
		[TestCase(typeof(OperationCanceledException))]
		public async Task ThrowsOriginalException(Type type)
		{
			var expected = (Exception)Activator.CreateInstance(type)!;
			using var cts = new CancellationTokenSource();

			var actual = await Assert.CatchAsync(() => ThrowAsync(expected).Cts(cts));

			Assert.That(actual, Is.SameAs(expected));
		}

		[Test]
		public async Task ThrowsTimeoutExceptionWhenCanceled()
		{
			using var cts = new CancellationTokenSource();
			var task = new TaskCompletionSource<bool>().Task.Cts(cts);

			cts.Cancel();

			await Assert.ThrowsAsync<TimeoutException>(() => task);
		}

		private static async Task ThrowAsync(Exception exception)
		{
			await Task.Yield();
			throw exception;
		}
	}
}
