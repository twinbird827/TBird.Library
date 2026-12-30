using System;
using System.Runtime.InteropServices;
using System.Text;
using Netkeiba.Models;
using TBird.Core;

namespace Netkeiba
{
	/// <summary>lib_lightgbm の C API で学習・予測するモデル</summary>
	/// <remarks>ML.NET の学習器には init_score（出発点）を渡せないので、直接呼ぶ</remarks>
	public class LightGbmModel : TBirdObject
	{
		private const int EarlyStoppingRounds = 100;

		private readonly BoosterHandle _booster;

		/// <summary>保存した文字列からモデルを復元する</summary>
		public LightGbmModel(string text)
		{
			Text = text;
			Check(LGBM_BoosterLoadModelFromString(text, out _, out _booster));
		}

		/// <summary>保存用の文字列</summary>
		public string Text { get; }

		/// <summary>学習・検証の行（Data は行優先の行列、Races は行ごとのレースの番号で同じレースの行は続ける。InitScore と Races は省略可）</summary>
		public readonly ref struct Rows(ReadOnlySpan<float> data, ReadOnlySpan<float> label, ReadOnlySpan<double> initScore = default, ReadOnlySpan<int> races = default)
		{
			public ReadOnlySpan<float> Data { get; } = data;
			public ReadOnlySpan<float> Label { get; } = label;
			public ReadOnlySpan<double> InitScore { get; } = initScore;
			public ReadOnlySpan<int> Races { get; } = races;
		}

		/// <summary>学習する。レースの番号を渡すと、レースの中でどの馬が勝つか（softmax）で学習し、検証の行を渡すと、100 回続けて改善しなければ止めて最良の反復数のモデルを返す</summary>
		/// <remarks>レースの番号を渡すときは、目的変数の合計をレースごとに 1 にし、parameters は objective=custom にする（ほかの目的関数では LightGBM が自作の勾配を受け付けない）。検証の行にはレースの番号が要る</remarks>
		/// <param name="iterations">反復数（検証の行を渡したときは上限）</param>
		public static (LightGbmModel Model, int Iterations) Train(string parameters, int iterations, Rows train, Rows valid = default)
		{
			using var trainset = CreateDataset(parameters, train, new DatasetHandle());
			using var validset = valid.Label.IsEmpty ? new DatasetHandle() : CreateDataset(parameters, valid, trainset);
			Check(LGBM_BoosterCreate(trainset, parameters, out var created));
			using var booster = created;

			var best = iterations;
			if (valid.Label.IsEmpty)
			{
				for (var i = 0; i < iterations; i++) Update(booster, train);
			}
			else
			{
				Check(LGBM_BoosterAddValidData(booster, validset));

				var min = double.PositiveInfinity;
				best = 1;
				for (var i = 1; i <= iterations && i - best <= EarlyStoppingRounds; i++)
				{
					Update(booster, train);
					var loss = GetLoss(GetScores(booster, 1, valid.Label.Length), valid.Label, valid.Races);
					if (loss < min) (min, best) = (loss, i);
				}
			}
			return (new LightGbmModel(Save(booster, best)), best);
		}

		/// <summary>レースごとの -Σ y log p（p はレース内 softmax）の、値 scores による勾配 p - y とヘッセ p(1 - p)</summary>
		public static (float[] Gradients, float[] Hessians) GetGradients(ReadOnlySpan<double> scores, ReadOnlySpan<float> labels, ReadOnlySpan<int> races)
		{
			var probs = RacePredictionExtension.Softmax(scores, races);
			var (gradients, hessians) = (new float[probs.Length], new float[probs.Length]);
			for (var i = 0; i < probs.Length; i++)
			{
				gradients[i] = (float)(probs[i] - labels[i]);
				hessians[i] = (float)(probs[i] * (1 - probs[i]));
			}
			return (gradients, hessians);
		}

		/// <summary>レースごとの -Σ y log p（p はレース内 softmax）の平均</summary>
		public static double GetLoss(ReadOnlySpan<double> scores, ReadOnlySpan<float> labels, ReadOnlySpan<int> races)
		{
			var probs = RacePredictionExtension.Softmax(scores, races);
			var (sum, count) = (0d, 0);
			for (var i = 0; i < probs.Length; i++)
			{
				if (i == 0 || races[i] != races[i - 1]) count++;
				if (0 < labels[i]) sum -= labels[i] * Math.Log(probs[i]);
			}
			return sum / count;
		}

		/// <summary>行優先の行列の各行の生のスコア（init_score を含まない）を返す</summary>
		public double[] Predict(ReadOnlySpan<float> data, int columns)
		{
			var result = new double[data.Length / columns];
			if (result.Length == 0) return result;
			Check(LGBM_BoosterPredictForMat(_booster, in MemoryMarshal.GetReference(data), Float32, result.Length, columns, 1, RawScore, 0, -1, string.Empty, out _, result));
			return result;
		}

		protected override void DisposeManagedResource()
		{
			_booster.Dispose();
			base.DisposeManagedResource();
		}

		private static DatasetHandle CreateDataset(string parameters, Rows rows, DatasetHandle reference)
		{
			var count = rows.Label.Length;
			if (count == 0 || rows.Data.Length % count != 0) throw new ArgumentException($"行列の要素数 {rows.Data.Length} が行数 {count} の倍数ではありません。");

			Check(LGBM_DatasetCreateFromMat(in MemoryMarshal.GetReference(rows.Data), Float32, count, rows.Data.Length / count, 1, parameters, reference, out var dataset));
			Check(LGBM_DatasetSetField(dataset, "label", in MemoryMarshal.GetReference(rows.Label), count, Float32));
			if (!rows.InitScore.IsEmpty) Check(LGBM_DatasetSetField(dataset, "init_score", in MemoryMarshal.GetReference(rows.InitScore), rows.InitScore.Length, Float64));
			return dataset;
		}

		/// <summary>1 回だけ学習を進める</summary>
		private static void Update(BoosterHandle booster, Rows train)
		{
			if (train.Races.IsEmpty)
			{
				Check(LGBM_BoosterUpdateOneIter(booster, out _));
				return;
			}
			var (gradients, hessians) = GetGradients(GetScores(booster, 0, train.Label.Length), train.Label, train.Races);
			Check(LGBM_BoosterUpdateOneIterCustom(booster, gradients, hessians, out _));
		}

		/// <summary>学習中の行の今の値（init_score を含む）を返す</summary>
		/// <param name="index">0 は学習の行、1 は検証の行</param>
		private static double[] GetScores(BoosterHandle booster, int index, int count)
		{
			var results = new double[count];
			Check(LGBM_BoosterGetPredict(booster, index, out _, results));
			return results;
		}

		private static string Save(BoosterHandle booster, int iterations)
		{
			Check(LGBM_BoosterSaveModelToString(booster, 0, iterations, 0, 0, out var length, null));
			var buffer = new byte[length];
			Check(LGBM_BoosterSaveModelToString(booster, 0, iterations, 0, length, out _, buffer));
			// 末尾の 1 バイトは終端の NUL
			return Encoding.UTF8.GetString(buffer, 0, buffer.Length - 1);
		}

		private static void Check(int result)
		{
			if (result != 0) throw new InvalidOperationException($"LightGBM: {Marshal.PtrToStringUTF8(LGBM_GetLastError())}");
		}

		private const string Dll = "lib_lightgbm";
		private const int Float32 = 0;
		private const int Float64 = 1;
		private const int RawScore = 1;

		private class DatasetHandle() : SafeHandle(IntPtr.Zero, true)
		{
			public override bool IsInvalid => handle == IntPtr.Zero;
			protected override bool ReleaseHandle() => LGBM_DatasetFree(handle) == 0;
		}

		private class BoosterHandle() : SafeHandle(IntPtr.Zero, true)
		{
			public override bool IsInvalid => handle == IntPtr.Zero;
			protected override bool ReleaseHandle() => LGBM_BoosterFree(handle) == 0;
		}

		[DllImport(Dll)] private static extern IntPtr LGBM_GetLastError();
		[DllImport(Dll)] private static extern int LGBM_DatasetCreateFromMat(in float data, int type, int rows, int columns, int rowMajor, string parameters, DatasetHandle reference, out DatasetHandle dataset);
		[DllImport(Dll)] private static extern int LGBM_DatasetSetField(DatasetHandle dataset, string name, in float data, int count, int type);
		[DllImport(Dll)] private static extern int LGBM_DatasetSetField(DatasetHandle dataset, string name, in double data, int count, int type);
		[DllImport(Dll)] private static extern int LGBM_DatasetFree(IntPtr dataset);
		[DllImport(Dll)] private static extern int LGBM_BoosterCreate(DatasetHandle dataset, string parameters, out BoosterHandle booster);
		[DllImport(Dll)] private static extern int LGBM_BoosterAddValidData(BoosterHandle booster, DatasetHandle dataset);
		[DllImport(Dll)] private static extern int LGBM_BoosterUpdateOneIter(BoosterHandle booster, out int finished);
		[DllImport(Dll)] private static extern int LGBM_BoosterUpdateOneIterCustom(BoosterHandle booster, float[] gradients, float[] hessians, out int finished);
		[DllImport(Dll)] private static extern int LGBM_BoosterGetPredict(BoosterHandle booster, int index, out long length, [Out] double[] results);
		[DllImport(Dll)] private static extern int LGBM_BoosterPredictForMat(BoosterHandle booster, in float data, int type, int rows, int columns, int rowMajor, int predictType, int startIteration, int iterations, string parameters, out long length, [Out] double[] result);
		[DllImport(Dll)] private static extern int LGBM_BoosterSaveModelToString(BoosterHandle booster, int startIteration, int iterations, int importance, long bufferLength, out long length, [Out] byte[]? buffer);
		[DllImport(Dll)] private static extern int LGBM_BoosterLoadModelFromString(string text, out int iterations, out BoosterHandle booster);
		[DllImport(Dll)] private static extern int LGBM_BoosterFree(IntPtr booster);
	}
}
