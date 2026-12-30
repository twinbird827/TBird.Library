using System.Threading.Tasks;

namespace Netkeiba
{
	public class STEP2Command : STEPBase
	{
		public STEP2Command(MainViewModel vm) : base(vm)
		{

		}

		protected override async Task ActionAsync(object dummy)
		{
			using (VM.BeginStep2())
			{
				await STEP2Generator.GenerateAsync(VM.S2Overwrite.IsChecked);
			}
		}
	}
}
