using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenControlCenter.Utility
{
	// Token: 0x02000007 RID: 7
	public class Language
	{
		// Token: 0x0600002F RID: 47
		[DllImport("kernel32", CharSet = CharSet.Unicode)]
		private static extern int GetPrivateProfileString(string section, string key, string def, StringBuilder retStr, int bufferSize, string filePath);

		// Token: 0x06000030 RID: 48
		[DllImport("kernel32")]
		private static extern long WritePrivateProfileString(string section, string key, string val, string filePath);

		// Token: 0x06000031 RID: 49 RVA: 0x000051D4 File Offset: 0x000033D4
		public Language()
		{
			this.path = Path.GetDirectoryName(Process.GetCurrentProcess().MainModule.FileName) + "\\mtlanguage.ini";
		}

		// Token: 0x06000032 RID: 50 RVA: 0x00005240 File Offset: 0x00003440
		public string Translation(string Text)
		{
			GetPrivateProfileString(this.lang, Text, this.Default, this.outStr, this.Size, this.path);
			return this.outStr.ToString();
		}

		// Token: 0x06000033 RID: 51 RVA: 0x00005282 File Offset: 0x00003482
		public void Load_language()
		{
			this.lang = Check_language();
		}

		// Token: 0x06000034 RID: 52 RVA: 0x00005294 File Offset: 0x00003494
		public static string Check_language()
		{
			byte[] appdata = InsydeDriver.GetAPPData(1, 2, 1);
			return appdata[0] switch
			{
				3 => "es",
				4 => "de",
				5 => "it",
				6 => Global.support_bit.CustomerID == 5 ? "ja-ep" : "ja",
				7 => "ko",
				8 => "zh-cn",
				9 => "zh-tw",
				10 => "fr-fr",
				11 => "fr-ca",
				12 => "pt-br",
				13 => "pt-pt",
				14 => "tr-tr",
				15 => "th-th",
				16 => "vi-vn",
				17 => "ru",
				18 => "ja-ep",
				19 => "id-ID",
				_ => "en-us",
			};
		}

		// Token: 0x04000017 RID: 23
		private readonly string path;

		// Token: 0x04000018 RID: 24
		private readonly StringBuilder outStr = new StringBuilder(255);

		// Token: 0x04000019 RID: 25
		private readonly string Default = "null";

		// Token: 0x0400001A RID: 26
		private readonly int Size = 255;

		// Token: 0x0400001B RID: 27
		private string lang = "en-US";
	}
}
