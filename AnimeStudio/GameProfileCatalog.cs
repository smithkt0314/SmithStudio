using System;
using System.Linq;

namespace AnimeStudio
{
    public sealed record GameProfileVariant(string Type, string DisplayName);
    public sealed record GameProfileChoice(string Name, string Category, GameProfileVariant[] Variants);

    public static class GameProfileCatalog
    {
        private static readonly (string Name, GameType[] Types)[] HoyoGames =
        [
            ("Genshin Impact", [GameType.GI, GameType.GI_Pack, GameType.GI_CB1, GameType.GI_CB2, GameType.GI_CB3, GameType.GI_CB3Pre]),
            ("Honkai Impact 3rd", [GameType.BH3, GameType.BH3Pre, GameType.BH3PrePre]),
            ("Honkai: Star Rail", [GameType.SR, GameType.SR_CB2]),
            ("Zenless Zone Zero", [GameType.ZZZ, GameType.ZZZ_CB1, GameType.ZZZ_CB2]),
            ("Nexus Anima", [GameType.HNA_CB1]), ("Petit Planet", [GameType.HYG_CB1]), ("Tears of Themis", [GameType.TOT])
        ];

        // Metadata only: key material never crosses the launcher boundary.
        public static GameProfileChoice[] GetProfiles()
        {
            GameProfileVariant Variant(Game game) => new(game.Type.ToString(), game.DisplayName);
            var choices = HoyoGames.Select(g => new GameProfileChoice(g.Name, nameof(GameCategory.Hoyo),
                g.Types.Select(GameManager.GetGame).Where(game => game != null).Select(Variant).ToArray())).ToList();
            choices.AddRange(GameManager.GetGames().Where(g => g.Category is GameCategory.Other or GameCategory.Unity)
                .Select(g => new GameProfileChoice(g.DisplayName, g.Category.ToString(), [Variant(g)])));
            return choices.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        }

        public static Game Resolve(string type, string displayName)
            => Enum.TryParse<GameType>(type, out var value) && Enum.IsDefined(value)
                ? GameManager.GetGames().FirstOrDefault(g => g.Type == value && g.DisplayName == displayName) : null;

        public static string Describe(Game game)
        {
            var group = HoyoGames.FirstOrDefault(p => p.Types.Contains(game.Type));
            return group.Name != null ? $"{group.Name} · {game.DisplayName}" : game.DisplayName;
        }
    }
}
