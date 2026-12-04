using System;
using System.Runtime.CompilerServices;

namespace KeepassTerminal
{
    /// <summary>UI language: Ukrainian when KeePass itself runs in Ukrainian, English otherwise.</summary>
    public static class L
    {
        static bool? _uk;

        public static bool Uk
        {
            get
            {
                if (_uk == null)
                {
                    // Outside KeePass (unit tests) KeePass.exe is absent: fall back to English.
                    try { _uk = DetectUk(); }
                    catch (Exception) { _uk = false; }
                }
                return _uk.Value;
            }
            set => _uk = value;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool DetectUk() =>
            string.Equals(KeePass.Program.Translation.Properties.Iso6391Code, "uk", StringComparison.OrdinalIgnoreCase);

        public static string T(string en, string uk) => Uk ? uk : en;
    }
}
