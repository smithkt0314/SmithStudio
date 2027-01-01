using System.Configuration;

namespace AnimeStudio.GUI.Properties
{
    internal sealed partial class Settings
    {
        [UserScopedSetting, DefaultSettingValue("")]
        public string AudioExtraExtensions
        { get => (string)this[nameof(AudioExtraExtensions)]; set => this[nameof(AudioExtraExtensions)] = value; }
    }
}
