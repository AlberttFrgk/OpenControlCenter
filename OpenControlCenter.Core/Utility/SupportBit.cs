namespace OpenControlCenter.Utility
{
	public class SupportBit
	{
		public bool OC_CPU { get; set; }

		public bool OC_MEM { get; set; }

		public bool OC_GPU { get; set; }

		public bool _3DHP { get; set; }

		public bool ESS { get; set; }

		public bool Switch_MSHybrid_DGPU { get; set; }

		public bool LightBar { get; set; }

		public bool LOGO { get; set; }

		public bool FanLess { get; set; }

		public bool UWP_PowerMode { get; set; }

		public bool UWP_Flexikey { get; set; }

		public bool UWP_FlexiAccess { get; set; }

		public bool UWP_PerkeyKB { get; set; }

		public bool UWP_RGBKB { get; set; }

		public bool UWP_GPUOC { get; set; }

		public bool UWP_CPUOC { get; set; }

		public bool UWP_FanSetting { get; set; }

		public bool MaxQ { get; set; }

		public byte CustomerID { get; set; }

		public bool AntiDust_Fan { get; set; }

		public bool FanOffset { get; set; } = true;

		public bool ACPIBridge_Load_Default { get; set; }

		public bool ECUpdate { get; set; }

		public bool TurboFan { get; set; }

		public bool DTT { get; set; }
	}
}
