namespace Tianji.UI;

/// <summary>标题栏里的聊天入口。新消息只更新这里的数字。</summary>
internal sealed class TianjiChatEntry : Button
{
    private readonly ToolTip _tip = ClientToolTips.Attach(new ToolTip());
    private readonly Font _entryFont;
    private ThemedContextMenuStrip? _enableMenu;
    private int _unread = -1;

    public TianjiChatEntry(float scale)
    {
        _entryFont = UiFont.PtCapped(UiFont.DefaultFamily, 8.5f * scale, 13f * scale);
        Font = _entryFont;
        Size = new Size(70, 22);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        Padding = Padding.Empty;
        UseVisualStyleBackColor = false;
        Cursor = Cursors.Hand;
        SetUnread(0);
    }

    public void SetPeer(string nickname, string maskedQq, bool chatEnabled)
    {
        string hint = $"对方是天机用户 · {nickname} {maskedQq}".TrimEnd();
        if (!chatEnabled) hint += " · 点击开启聊天";
        _tip.SetToolTip(this, hint);
        AccessibleDescription = hint;
    }

    public void SetUnread(int unread)
    {
        if (_unread == unread) return;
        _unread = unread;
        Text = unread == 0 ? "聊天" : "消息 " + (unread > 99 ? "99+" : unread.ToString());
        AccessibleName = unread == 0 ? "天机聊天" : $"天机聊天，{unread} 条未读消息";
        BackColor = unread == 0 ? SystemColors.Control : Color.FromArgb(255, 225, 166);
        ForeColor = unread == 0 ? SystemColors.ControlText : Color.FromArgb(96, 53, 5);
    }

    public void ShowEnableChoice(Action enable)
    {
        _enableMenu?.Dispose();
        _enableMenu = new ThemedContextMenuStrip();
        _enableMenu.Items.Add("开启并打开聊天", null, (_, _) => enable());
        _enableMenu.Show(this, new Point(0, Height));
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!Visible) _enableMenu?.Close();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _enableMenu?.Dispose(); _tip.Dispose(); _entryFont.Dispose(); }
        base.Dispose(disposing);
    }
}
