using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TBird.Core;

namespace Netkeiba.Models
{
	/// <summary>保存する割安度モデル。予想時に学習時と同じ特徴量を作るための区切り・回帰も持つ</summary>
	public class ValueModel
	{
		public static string FilePath { get; } = PathSetting.GetPath(@"model\Value.json");

		/// <summary>LightGBM のモデル文字列</summary>
		public string Model { get; set; } = string.Empty;

		/// <summary>発走 10 分前から確定までの市場の勝率の変化を当てる回帰のモデル文字列</summary>
		public string Drift { get; set; } = string.Empty;

		public string[] Columns { get; set; } = [];

		/// <summary>条件の列ごとの区切り。値の種類が少なく区切らない列は null</summary>
		public double[]?[] Edges { get; set; } = [];

		/// <summary>見込みの回帰のモデル文字列。キーは年、値は種類の順</summary>
		public Dictionary<int, string[]> Regressions { get; set; } = [];

		public void Save()
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath).NotNull());
			// 書きかけで落ちても前のモデルで予想できるよう、書き終えてから置き換える
			var temp = FilePath + ".tmp";
			File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this));
			File.Move(temp, FilePath, true);
		}

		public static ValueModel Load()
		{
			if (!File.Exists(FilePath)) throw new InvalidOperationException($"モデルがありません: {FilePath}");

			var model = JsonSerializer.Deserialize<ValueModel>(File.ReadAllBytes(FilePath)).NotNull();
			if (!model.Columns.SequenceEqual(ValueHistory.Columns)) throw new InvalidOperationException("モデルの特徴量が今のプログラムと違います。STEP3 をやり直してください。");
			return model;
		}

		public static void Delete() => FileUtil.Delete(FilePath);
	}
}
