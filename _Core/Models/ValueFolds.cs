using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using TBird.Core;

namespace Netkeiba.Models
{
	/// <summary>年ごとに、前年までの行で学習した割安度モデル</summary>
	/// <remarks>組のモデルの列に使う。前年までの行は後から増えないので、毎週作り直さず保存して使い回す。過去のオッズを取り込んだときと、列名を変えずに列の式か反復数を変えたときは気づけないので、ファイルを消してから STEP3 をやり直す</remarks>
	public class ValueFolds
	{
		public static string FilePath { get; } = PathSetting.GetPath(@"model\ValueFolds.json");

		public string[] Columns { get; set; } = [];

		/// <summary>学習の LightGBM のパラメータ</summary>
		public string Parameters { get; set; } = string.Empty;

		/// <summary>キーは予測する年</summary>
		public Dictionary<int, Fold> Years { get; set; } = [];

		/// <summary>1 年分のモデル文字列。値の意味は ValueModel の同じ名前と同じ</summary>
		public record Fold(string[] Models, string Drift);

		public void Save() => ValueModel.Write(FilePath, this);

		public static ValueFolds Load(string parameters) => Parse(File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : "{}"u8.ToArray(), parameters);

		/// <summary>保存した JSON を読む。列名かパラメータが今と違えば、モデルを全部捨てた空の状態を返す</summary>
		public static ValueFolds Parse(byte[] json, string parameters)
		{
			var folds = JsonSerializer.Deserialize<ValueFolds>(json).NotNull();
			return folds.Columns.SequenceEqual(ValueHistory.Columns) && folds.Parameters == parameters
				? folds
				: new() { Columns = ValueHistory.Columns, Parameters = parameters };
		}
	}
}
