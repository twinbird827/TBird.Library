using System;
using System.Data;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Threading.Tasks;
using NUnit.Framework;

namespace TBird.DB.Tests
{
	public class DbControlTransactionTests
	{
		// #452: 前のトランザクションが終わらないとき、BeginTransaction が待ち続けず、接続タイムアウトの秒数で時間切れになることを固定する。

		[Test]
		public async Task ThrowsTimeoutExceptionWhenPreviousTransactionRemains()
		{
			using var control = new FakeControl();
			await control.BeginTransaction();

			var second = control.BeginTransaction();

			await AssertCompletesAsync(second);
			await Assert.ThrowsAsync<TimeoutException>(() => second);
		}

		[Test]
		public async Task BeginsWhenPreviousTransactionCommitsInTime()
		{
			using var control = new FakeControl();
			await control.BeginTransaction();

			var second = control.BeginTransaction();
			// 接続タイムアウトの 1 をミリ秒と扱うと時間切れになり、秒と扱えば間に合う長さ。
			await Task.Delay(200);
			control.Commit();

			await AssertCompletesAsync(second);
			await second;
		}

		// Task.WaitAsync の上限は同じ TimeoutException を投げ、BeginTransaction の時間切れと区別できない。
		private static async Task AssertCompletesAsync(Task task)
		{
			var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));

			Assert.That(completed, Is.SameAs(task), "BeginTransaction が待ち続けている");
		}

		private class FakeControl : DbControl
		{
			public FakeControl() : base("")
			{
			}

			public override DbConnection CreateConnection(string connectionString) => new FakeConnection();
		}

		private class FakeConnection : DbConnection
		{
			private ConnectionState _state = ConnectionState.Closed;

			public override int ConnectionTimeout => 1;

			[AllowNull]
			public override string ConnectionString { get; set; } = "";

			public override string Database => "";

			public override string DataSource => "";

			public override string ServerVersion => "";

			public override ConnectionState State => _state;

			public override void Open() => _state = ConnectionState.Open;

			public override void Close() => _state = ConnectionState.Closed;

			public override void ChangeDatabase(string databaseName) => throw new NotSupportedException();

			protected override DbTransaction BeginDbTransaction(IsolationLevel isolationLevel) => new FakeTransaction(this);

			protected override DbCommand CreateDbCommand() => throw new NotSupportedException();
		}

		private class FakeTransaction : DbTransaction
		{
			public FakeTransaction(DbConnection connection)
			{
				DbConnection = connection;
			}

			public override IsolationLevel IsolationLevel => IsolationLevel.Unspecified;

			protected override DbConnection DbConnection { get; }

			public override void Commit()
			{
			}

			public override void Rollback()
			{
			}
		}
	}
}
