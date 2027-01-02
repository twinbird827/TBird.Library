using Codeplex.Data;
using Netkeiba.Models;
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
				(_command = _command ?? STEPBase.CreateCommand(ActionAsync)).Execute(null);
			}, nameof(IsChecked), false);
		}

		private IRelayCommand? _command;

		private async Task ActionAsync(object dummy)
		{
			if (!IsChecked) return;

			using var step4 = MainViewModel.BeginStep4();

			var (predictions, pairs) = await RacePrediction.PredictShutsubaAsync(Value);
			if (!predictions.Any()) return;

			var race = predictions[0].Detail.Race;
			var header = $"[{race.RaceId}] [{race.Place}] [R{race.RaceId.Right(2)}] [{race.Grade}] {race.CourseName} {RacePrediction.GetValueBetText(predictions, AppSetting.Instance.ValueLine)}";

			var arr = predictions.Select(x => new STEP4ResultItem(x)).ToArray();

			var (bets, message) = RacePrediction.GetPairBets(pairs, AppSetting.Instance.PairValueLine);

			MainViewModel.SetS4Result(new STEP4ResultEntry(header, arr, bets, message));
		}

	}
}