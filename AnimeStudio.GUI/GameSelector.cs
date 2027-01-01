using System;
using System.Linq;
using System.Windows.Forms;

namespace AnimeStudio.GUI
{
    partial class GameSelector : Form
    {
        private sealed record Profile(string Name, GameCategory Category, Game[] Variants)
        {
            public override string ToString() => Name;
        }

        private readonly MainForm _parent;
        private readonly Profile[] profiles;
        private Game selectedGame;
        private Game preferredGame;
        private bool refreshing;

        public GameSelector(MainForm parent)
        {
            _parent = parent;
            // Read fresh profiles: editing UnityCN keys can rebuild GameManager during this run.
            profiles = GameProfileCatalog.GetProfiles().Select(p => new Profile(p.Name, Enum.Parse<GameCategory>(p.Category),
                p.Variants.Select(v => GameProfileCatalog.Resolve(v.Type, v.DisplayName)).Where(g => g != null).ToArray())).ToArray();
            selectedGame = Studio.Game;
            InitializeComponent();
            gameTypeCombo.SelectedIndex = 0;
            customKeyText.Text = selectedGame is UnityCNGame custom && custom.Type == GameType.UnityCNCustomKey
                ? custom.Key.Key : Properties.Settings.Default.lastUnityCNKey;
        }

        private void gameTypeCombo_SelectedIndexChanged(object sender, EventArgs e) => RefreshGames();

        private static bool SameGame(Game a, Game b) => a != null && b != null && a.Type == b.Type && a.DisplayName == b.DisplayName;

        private void RefreshGames()
        {
            if (refreshing) return;
            var previous = selectedGame ?? preferredGame;
            var search = searchText.Text.Trim();
            var category = gameTypeCombo.SelectedIndex switch
            { 1 => GameCategory.Hoyo, 2 => GameCategory.Other, 3 => GameCategory.Unity, _ => (GameCategory?)null };
            var matches = profiles.Where(p => (!category.HasValue || p.Category == category)
                && (p.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                    || p.Variants.Any(g => g.DisplayName.Contains(search, StringComparison.CurrentCultureIgnoreCase)))).ToArray();
            refreshing = true;
            gameCombo.BeginUpdate();
            try
            {
                gameCombo.Items.Clear(); gameCombo.Items.AddRange(matches);
                var index = Array.FindIndex(matches, p => p.Variants.Any(g => SameGame(g, previous)));
                // A single search result is unambiguous; otherwise require an explicit selection.
                gameCombo.SelectedIndex = index >= 0 ? index : matches.Length == 1 ? 0 : -1;
                gameCombo.Enabled = matches.Length > 0;
                resultLabel.Text = matches.Length == 0 ? "No profiles found. Try another name or category."
                    : $"{matches.Length} {(matches.Length == 1 ? "profile" : "profiles")} · Type in the list to jump to a name.";
            }
            finally { gameCombo.EndUpdate(); refreshing = false; }
            SelectProfile(previous);
        }

        private void gameCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (!refreshing) SelectProfile(selectedGame);
        }

        private void SelectProfile(Game previous)
        {
            refreshing = true;
            try
            {
                hoyoCombo.Items.Clear();
                var profile = gameCombo.SelectedItem as Profile;
                selectedGame = null;
                versionPanel.Visible = profile?.Variants.Length > 1;
                if (profile != null)
                {
                    hoyoCombo.DisplayMember = nameof(Game.DisplayName);
                    hoyoCombo.Items.AddRange(profile.Variants);
                    var index = Array.FindIndex(profile.Variants, g => SameGame(g, previous));
                    hoyoCombo.SelectedIndex = Math.Max(0, index);
                    selectedGame = profile.Variants[hoyoCombo.SelectedIndex];
                }
            }
            finally { refreshing = false; }
            UpdateSelection();
        }

        private void hoyoCombo_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (refreshing) return;
            selectedGame = hoyoCombo.SelectedItem as Game;
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            var custom = selectedGame?.Type == GameType.UnityCNCustomKey;
            keyPanel.Visible = custom;
            var key = customKeyText.Text.Trim();
            var validKey = key.Length is 32 or 48 or 64 && key.All(Uri.IsHexDigit);
            confirmBtn.Enabled = selectedGame != null && (!custom || validKey);
            var isCurrent = SameGame(selectedGame, Studio.Game);
            if (selectedGame is UnityCNGame candidate)
                isCurrent &= Studio.Game is UnityCNGame current && current.Key.Key == (custom ? key : candidate.Key.Key);
            var profile = gameCombo.SelectedItem as Profile;
            selectionTitle.Text = selectedGame == null ? "Select a game profile to continue"
                : profile.Category == GameCategory.Hoyo ? $"{profile.Name} · {selectedGame.DisplayName}" : selectedGame.DisplayName;
            selectionHint.Text = selectedGame == null ? "Search by name, or narrow the list with a category."
                : isCurrent ? "Current profile. Confirming keeps your workspace open."
                : "Changing profiles clears the current workspace before the next import.";
            keyHint.Text = key.Length == 0 || validKey ? "Hexadecimal key · 32, 48 or 64 characters (0–9, A–F)."
                : "Use 32, 48 or 64 hexadecimal characters (0–9, A–F).";
            keyHint.ForeColor = key.Length == 0 || validKey ? StudioUi.Muted : System.Drawing.Color.IndianRed;
            if (selectedGame != null) preferredGame = selectedGame;
        }

        internal static string Describe(Game game) => GameProfileCatalog.Describe(game);

        private void confirmBtn_Click(object sender, EventArgs e)
        {
            UpdateSelection();
            if (!confirmBtn.Enabled) return;
            var changed = !SameGame(selectedGame, Studio.Game);
            if (selectedGame is UnityCNGame candidate)
                changed |= Studio.Game is not UnityCNGame current || candidate.Key.Key != current.Key.Key;
            if (selectedGame.Type == GameType.UnityCNCustomKey && selectedGame is UnityCNGame unityCNGame)
            {
                changed |= Studio.Game is not UnityCNGame active || active.Key.Key != customKeyText.Text.Trim();
                unityCNGame.Key.Key = customKeyText.Text.Trim();
                Properties.Settings.Default.lastUnityCNKey = unityCNGame.Key.Key;
                Properties.Settings.Default.Save();
            }
            if (changed) _parent.updateGame(selectedGame);
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
