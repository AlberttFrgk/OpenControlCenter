namespace OpenControlCenter.Utility
{
	public static class Global
	{
		public static readonly RWReg RW_REG = new RWReg();

		public static readonly SupportBit support_bit = new SupportBit();

		public static readonly byte[] kled_kb_array = new byte[255];

		public static int Flexikey_LED_Language { get; set; }
	}
}
