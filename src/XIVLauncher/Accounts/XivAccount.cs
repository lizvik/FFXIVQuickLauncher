using AdysTech.CredentialManager;
using Newtonsoft.Json;
using System.ComponentModel;
using System.Net;

namespace XIVLauncher.Accounts
{
    public class XivAccount
    {
        [JsonIgnore]
        public string Id => $"{UserName}-{UseOtp}-{UseSteamServiceAccount}";
        public override string ToString() => Id;
        public string UserName { get; private set; }
        public string SdoAreaId { get; set; } = "1";
        public XIVLauncher.Common.Game.SdoLoginType SdoLoginType { get; set; }
        public bool FastLoginEnabled { get; set; } = true;

        [JsonIgnore]
        public string Password
        {
            get => ReadSecret("PASSWORD");
            set => WriteSecret("PASSWORD", value);
        }

        [JsonIgnore]
        public string FastLoginKey
        {
            get => ReadSecret("FASTLOGIN");
            set => WriteSecret("FASTLOGIN", value);
        }

        private const int ErrorNotFound = 1168;

        private string SecretName(string kind) => $"XIVLAUNCHERCN-{kind}-{UserName.ToLowerInvariant()}";
        private string ReadSecret(string kind) => CredentialManager.GetCredentials(SecretName(kind))?.Password ?? string.Empty;
        private void WriteSecret(string kind, string value)
        {
            var target = SecretName(kind);
            if (string.IsNullOrEmpty(value))
            {
                if (CredentialManager.GetCredentials(target) == null)
                    return;

                try
                {
                    CredentialManager.RemoveCredentials(target);
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorNotFound)
                {
                    // Credential was already absent.
                }

                return;
            }
            if (!CredentialManager.SaveCredentials(target, new NetworkCredential(UserName, value)))
                throw new Win32Exception("无法保存国服登录凭据。");
        }

        public bool SavePassword { get; set; }
        public bool UseSteamServiceAccount { get; set; }
        public bool UseOtp { get; set; }

        public string ChosenCharacterName;
        public string ChosenCharacterWorld;

        public string ThumbnailUrl;

        public string LastSuccessfulOtp;

        public XivAccount(string userName)
        {
            UserName = userName.ToLower();
        }

        public string FindCharacterThumb()
        {
            if (string.IsNullOrEmpty(ChosenCharacterName) || string.IsNullOrEmpty(ChosenCharacterWorld))
                return null;

            // STUB
            return null;
        }
    }
}
