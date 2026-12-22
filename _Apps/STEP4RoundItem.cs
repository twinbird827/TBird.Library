using Codeplex.Data;
using Netkeiba.Models;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TBird.Core;
using TBird.Wpf;

namespace Netkeiba
{
	public class STEP4RoundItem : CheckboxItemModel
	{
		public STEP4RoundItem(string raceid) : base(raceid, $"R{raceid.Right(2)}")
		{
			AddOnPropertyChanged(this, (sender, e) =>
			{
				(_command = _command ?? RelayCommand.Create(ActionAsync, _ => true)).Execute(null);
			}, nameof(IsChecked), false);
		}

		private IRelayCommand? _command;

		private void SetResult(string header, STEP4ResultItem[] items) => MainViewModel.SetS4Result(header, items);

		private async Task ActionAsync(object dummy)
		{
			if (!IsChecked) return;

			RacePrediction[] predictions;
			try
			{
				predictions = await RacePrediction.PredictShutsubaAsync(Value);
			}
			catch (Exception ex)
			{
				// 例外のまま RelayCommand に渡すとログにしか残らず、発売前で予想できない理由が画面に出ない
				MessageService.Exception(ex);
				MessageService.Error(ex.Message);
				return;
			}
			if (!predictions.Any()) return;

			var race = predictions[0].Detail.Race;
			var header = $"[{race.RaceId}] [{race.Place}] [R{race.RaceId.Right(2)}] [{race.Grade}] {race.CourseName}";

			var arr = predictions.Select(x => new STEP4ResultItem(x)).ToArray();

			SetResult(header, arr);
		}

	}
}