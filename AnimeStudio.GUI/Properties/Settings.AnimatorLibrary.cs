using System.Configuration;

namespace AnimeStudio.GUI.Properties
{
    internal sealed partial class Settings
    {
        [UserScopedSetting, DefaultSettingValue("[]")]
        public string AnimatorLibrary
        {
            get => (string)this[nameof(AnimatorLibrary)];
            set => this[nameof(AnimatorLibrary)] = value;
        }
    }
}
