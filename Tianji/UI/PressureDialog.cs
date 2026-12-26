using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed class PressureDialog : ClientSurfaceForm
{
    internal sealed record Selection(TeamPet Pet, int TargetHp);
    internal sealed record Snapshot(TeamPet[] Team, int? GuardianHp);
    [System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
    internal sealed record PetPreference(int Species, uint CatchTime, int Slot, bool RegularPicked, bool SnowPicked, int TargetHp);
    [System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
    internal sealed record Preferences(PressureMode Mode, PetPreference[] Pets);

    public PressurePlan? Result { get; private set; }
    public Selection[] SelectedPets { get; private set; } = Array.Empty<Selection>();
    public Preferences? SavedPreferences { get; private set; }
    public int? GuardianHp { get; private set; }

    public PressureDialog(TeamPet[] initial, Func<TeamPet, string> label,
        Func<Task<Snapshot?>>? refreshTeam = null, PressureMode initialMode = PressureMode.Potions,
        Preferences? remembered = null)
    {
        Text = "天机 · 自定义压血方案";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(420, 386);
        Font = TjTheme.Ui;
        BackColor = TjTheme.Pane;

        Controls.Add(new Label { Text = "压血方式", Bounds = new Rectangle(18, 14, 72, 23) });
        var mode = new ComboBox { Bounds = new Rectangle(92, 10, 205, 27), DropDownStyle = ComboBoxStyle.DropDownList };
        mode.Items.AddRange(["普通压血（药剂）", "压背包一血（自动找辅助）", "光雪压90血（固定扣血）"]);
        mode.SelectedIndex = initialMode switch { PressureMode.OneHp => 1, PressureMode.SnowForty => 2, _ => 0 };
        Controls.Add(mode);
        var status = new Label { Bounds = new Rectangle(18, 45, 384, 22), AutoEllipsis = true };
        var refresh = new Button { Text = "刷新背包", Bounds = new Rectangle(305, 10, 97, 28) };
        var start = new Button { Text = "开始压血", Bounds = new Rectangle(202, 342, 96, 30), DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "取消", Bounds = new Rectangle(308, 342, 94, 30), DialogResult = DialogResult.Cancel };
        var help = new Label { Bounds = new Rectangle(18, 248, 384, 85) };
        var targetHeading = new Label { Text = "最终血量", Bounds = new Rectangle(320, 72, 82, 19) };
        var rows = new (CheckBox Pick, NumericUpDown Target)[6];
        Controls.AddRange(new Control[]
        {
            status, refresh, start, cancel,
            new Label { Text = "背包宠物", Bounds = new Rectangle(18, 72, 268, 19) },
            targetHeading,
            help,
        });
        for (int i = 0; i < rows.Length; i++)
        {
            int y = 91 + i * 26;
            var pick = new CheckBox { Bounds = new Rectangle(18, y, 295, 25), AutoEllipsis = true };
            var target = new NumericUpDown
            {
                Bounds = new Rectangle(320, y, 82, 24), Maximum = ushort.MaxValue + PressurePotions.MaxGuardianHp, Enabled = false,
            };
            pick.CheckedChanged += (_, _) => target.Enabled = pick.Checked && mode.SelectedIndex == 0;
            rows[i] = (pick, target);
            Controls.Add(pick);
            Controls.Add(target);
        }
        AcceptButton = start;
        CancelButton = cancel;
        // 普通/压1原本共用勾选；固定40使用独立勾选，不能因禁选其他宠而丢失原选择。
        var ordinaryTargets = new Dictionary<(int Species, uint CatchTime, int Slot), decimal>();
        var regularPicks = new Dictionary<(int Species, uint CatchTime, int Slot), bool>();
        var snowPicks = new Dictionary<(int Species, uint CatchTime, int Slot), bool>();
        int previousMode = mode.SelectedIndex;
        bool refreshing = false, refreshFailed = false;
        int? guardianHp = null;
        static (int Species, uint CatchTime, int Slot) Key(TeamPet pet) =>
            (pet.Species, pet.CatchTime, pet.CatchTime == 0 ? pet.Slot : 0);
        static bool IsSnowTarget(TeamPet? pet) => pet is { Species: 2368, CatchTime: > 0 };
        // 跨局只按已确认的捕获实例恢复；0捕获时间和同身份重复项均不自动套用旧宠目标。
        foreach (var group in (remembered?.Pets ?? Array.Empty<PetPreference>())
            .Where(p => p is not null && p.CatchTime > 0 && p.Species > 0 && p.TargetHp is >= 0
                && p.TargetHp <= ushort.MaxValue + PressurePotions.MaxGuardianHp)
            .GroupBy(p => (p.Species, p.CatchTime)))
        {
            if (group.Count() != 1) continue;
            var saved = group.Single(); var key = (saved.Species, saved.CatchTime, 0);
            regularPicks[key] = saved.RegularPicked; snowPicks[key] = saved.SnowPicked; ordinaryTargets[key] = saved.TargetHp;
        }

        void SaveRows(int shownMode)
        {
            foreach (var row in rows)
            {
                if (row.Pick.Tag is not TeamPet pet) continue;
                var key = Key(pet);
                if (shownMode == 2)
                {
                    if (IsSnowTarget(pet)) snowPicks[key] = row.Pick.Checked;
                }
                else
                {
                    regularPicks[key] = row.Pick.Checked;
                    if (shownMode == 0) ordinaryTargets[key] = row.Target.Value;
                }
            }
        }

        void UpdateAvailability(bool updateText = true)
        {
            int count = rows.Count(row => row.Pick.Tag is TeamPet);
            int snow = rows.Count(row => IsSnowTarget(row.Pick.Tag as TeamPet));
            bool identified = rows.All(row => row.Pick.Tag is not TeamPet pet || pet.CatchTime != 0);
            start.Enabled = !refreshing && !refreshFailed && identified
                && (mode.SelectedIndex != 0 || guardianHp.HasValue) && (mode.SelectedIndex == 2 ? snow > 0 : count > 0);
            if (!updateText || refreshing) return;
            status.Text = refreshFailed ? "背包尚未刷新成功，请重新刷新。"
                : mode.SelectedIndex == 2 ? snow > 0
                    ? $"背包有 {snow} 只光之雪莉，本次只处理勾选项。"
                    : "请先携带光之雪莉并刷新背包，确认实例后开始。"
                : mode.SelectedIndex == 0 && guardianHp is null ? "未读到当前守护加血，请刷新背包后再开始。"
                : count > 0 ? $"背包有 {count} 只宠物，本次只处理勾选项。" : "还没有背包数据。";
        }

        void ApplyRows()
        {
            bool one = mode.SelectedIndex == 1, snow = mode.SelectedIndex == 2;
            foreach (var row in rows)
            {
                if (row.Pick.Tag is not TeamPet pet)
                {
                    row.Pick.Checked = false;
                    row.Pick.Enabled = row.Target.Enabled = false;
                    continue;
                }
                var key = Key(pet);
                bool eligible = !snow || IsSnowTarget(pet);
                row.Pick.Enabled = eligible;
                row.Pick.Checked = snow ? eligible && (snowPicks.TryGetValue(key, out bool chosen) ? chosen : remembered is null)
                    : regularPicks.GetValueOrDefault(key);
                row.Target.Value = snow ? 40 : one ? 1 : ordinaryTargets.GetValueOrDefault(key);
                row.Target.Enabled = mode.SelectedIndex == 0 && row.Pick.Checked;
            }
            UpdateAvailability();
        }

        void UpdateHelp()
        {
            help.Text = mode.SelectedIndex switch
            {
                1 => "支持满6只背包和多选，逐只处理，辅助自动借还，最后恢复原队伍。最终背包1血须守护加50。\n辅助会耗HP/PP，按库存补药；缺技能时提示手动配置。",
                2 => "仅处理原背包光之雪莉：裸血40，战内90（守护+50）。\n借用辅助；按本方案所需补购普通HP药剂。\n辅助须已带技能，缺技请手动配置，不自动换技。\n结束归还辅助并恢复原队伍。",
                _ => guardianHp is { } energy
                    ? $"对局血量 = 背包血量 + 守护{energy}；已自动适配。\n需压低时临时卸血脉，最多1场后还原。\n按实际剩血补药；填0保持阵亡，其他须大于{energy}。\n优先库存，缺额补购；不能精确达到会提示。"
                    : "正在读取本人守护加血，未知时不按50换算。\n读取后自动换算背包目标、按实际剩血补药。\n需压低时最多1场并恢复血脉，不反复压血。"
            };
            targetHeading.Text = mode.SelectedIndex == 0 ? "对局血量" : "裸血目标";
            foreach (var row in rows)
                if (row.Pick.Tag is TeamPet pet) row.Target.AccessibleName = label(pet) + " " + targetHeading.Text;
            start.Text = mode.SelectedIndex switch { 1 => "开始压背包一血", 2 => "开始压90血", _ => "开始压血" };
        }
        void ModeChanged()
        {
            SaveRows(previousMode);
            previousMode = mode.SelectedIndex;
            ApplyRows();
            UpdateHelp();
        }
        mode.SelectedIndexChanged += (_, _) => ModeChanged();
        ModeChanged();

        void SetPets(TeamPet[] team)
        {
            SaveRows(mode.SelectedIndex);
            for (int i = 0; i < rows.Length; i++)
            {
                var (pick, target) = rows[i];
                var pet = i < team.Length ? team[i] : null;
                pick.Tag = pet;
                pick.Visible = target.Visible = pet is not null;
                if (pet is null) { pick.Checked = false; pick.Enabled = target.Enabled = false; continue; }
                pick.Text = label(pet);
                target.AccessibleName = pick.Text + " " + targetHeading.Text;
            }
            ApplyRows();
        }

        async Task RefreshAsync()
        {
            if (refreshTeam is null || !refresh.Enabled) return;
            refreshing = true;
            bool received = false;
            refresh.Enabled = start.Enabled = false;
            status.Text = "正在读取背包…";
            try
            {
                var snapshot = await refreshTeam();
                if (IsDisposed) return;
                guardianHp = snapshot?.GuardianHp;
                UpdateHelp();
                if (snapshot is null) status.Text = "没收到背包数据。进游戏场景后再刷新。";
                else { received = true; refreshFailed = false; SetPets(snapshot.Team); }
            }
            finally
            {
                if (!IsDisposed)
                {
                    refreshing = false;
                    refreshFailed = !received;
                    refresh.Enabled = true;
                    UpdateAvailability(updateText: received);
                }
            }
        }

        refresh.Enabled = refreshTeam is not null;
        SetPets(initial);
        // 战斗摘要可能只有物种/槽位；先取得真实捕获实例，否则上次方案既不能匹配也不能保存。
        Shown += async (_, _) => await RefreshAsync(); // 每次新读本人守护，不能借用跨局/跨场景旧缓存。
        refresh.Click += async (_, _) => await RefreshAsync();
        start.Click += (_, _) =>
        {
            if (refreshing || refreshFailed || mode.SelectedIndex == 0 && guardianHp is null)
            { DialogResult = DialogResult.None; return; }
            bool snow = mode.SelectedIndex == 2;
            var selected = rows.Where(row => row.Pick.Checked && row.Pick.Tag is TeamPet &&
                    (!snow || IsSnowTarget(row.Pick.Tag as TeamPet)))
                .Select(row => new Selection((TeamPet)row.Pick.Tag!, snow ? 40 : (int)row.Target.Value)).ToArray();
            if (selected.Length == 0)
            {
                status.Text = snow ? "请至少勾选一只已确认实例的光之雪莉。" : "请至少勾选一只宠物。";
                DialogResult = DialogResult.None;
                return;
            }
            var invalid = mode.SelectedIndex == 0 ? selected.FirstOrDefault(p =>
                !PressurePotions.CanPrepareBattleTarget(p.TargetHp, guardianHp!.Value, p.Pet.BagMaxHp, p.Pet.BagHp)) : null;
            if (invalid is not null)
            {
                status.Text = $"{invalid.Pet.Slot}号目标无法精确配药（守护+{guardianHp}），请调整目标。";
                DialogResult = DialogResult.None;
                return;
            }
            SelectedPets = selected;
            GuardianHp = guardianHp;
            SaveRows(mode.SelectedIndex);
            SavedPreferences = new(mode.SelectedIndex switch { 1 => PressureMode.OneHp, 2 => PressureMode.SnowForty, _ => PressureMode.Potions },
                rows.Where(row => row.Pick.Tag is TeamPet { CatchTime: > 0 }).Select(row =>
                {
                    var pet = (TeamPet)row.Pick.Tag!; var key = Key(pet);
                    return new PetPreference(pet.Species, pet.CatchTime, pet.Slot, regularPicks.GetValueOrDefault(key),
                        snowPicks.TryGetValue(key, out bool snowChosen) ? snowChosen : remembered is null && IsSnowTarget(pet),
                        (int)ordinaryTargets.GetValueOrDefault(key));
                }).ToArray());
            Result = new PressurePlan(TargetHp: mode.SelectedIndex switch { 1 => 1, 2 => 40, _ => 0 },
                Slots: selected.Select(p => p.Pet.Slot).ToArray(),
                Mode: mode.SelectedIndex switch { 1 => PressureMode.OneHp, 2 => PressureMode.SnowForty, _ => PressureMode.Potions });
        };
    }
}
