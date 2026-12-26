using System.Drawing;
using System.Windows.Forms;
using Tianji.Core;
using Tianji.Core.Behavior;
using Tianji.Core.Combat;

namespace Tianji.UI;

internal sealed class BattleMarkGroupedOrderPane : UserControl
{
    private readonly CheckOrderListBox _list=new(){IntegralHeight=false,DrawMode=DrawMode.OwnerDrawFixed};
    private readonly NumericUpDown _position=new(){Minimum=1,Maximum=1,Value=1,Bounds=new(388,264,94,26)};
    private readonly Label _note=new(){Bounds=new(12,358,365,40)};
    private readonly List<Button> _moveButtons = new();
    private readonly List<string> _previous,_previousCounters;
    private List<string> _groups;
    private Dictionary<string,bool> _visibility;
    private readonly bool _groupsMode;
    private readonly List<BattleMarkOrderItem> _counters;
    private readonly List<BattleMarkOrderItem> _visible=new();
    private readonly Dictionary<string,Image?> _images=new(StringComparer.Ordinal);
    private readonly Func<TeamPet[]?>? _readTeam;
    private HashSet<string> _teamKeys=new(StringComparer.Ordinal);
    private int? _teamCount;
    private bool _quick;
    private bool GroupsMode=>_groupsMode;

    internal BattleMarkGroupedOrderPane(AppConfig config,bool groupsMode,Func<TeamPet[]?>? readTeam=null,
        IReadOnlyDictionary<string,bool>? groupVisibility=null)
    {
        AutoScaleMode=AutoScaleMode.None;_readTeam=readTeam;_groupsMode=groupsMode;
        _previous=config.MarkDisplayOrder?.ToList()??new();
        _previousCounters=(config.TianjiCounterDisplayOrder??config.MarkDisplayOrder)?.ToList()??new();
        _groups=BattleMarkGroups.ArrangeGroups(config.MarkGroupDisplayOrder,config.MarkDisplayOrder);
        _visibility=BattleMarkGroups.CopyVisibility(groupVisibility);
        _counters=BattleMarkGroups.CounterItems(_previousCounters).ToList();
        if(GroupsMode)
        {
            _position.Minimum=BattleMarkGroups.PortraitGroupCount+1;
            Controls.Add(new Label{Text="勾选显示整组。头像异常固定在最前。",Bounds=new(12,8,365,24)});
        }
        else
        {
            var quick=new CheckBox{Text="按本队快速排序",Bounds=new(12,8,160,24)};
            quick.CheckedChanged+=(_,_)=>{_quick=quick.Checked;if(_quick)ReadTeam();RefreshList();};
            Controls.Add(quick);
        }
        var find=new TextBox{PlaceholderText="定位：类型、宠物或标记名称",Bounds=new(12,36,365,25)};
        find.TextChanged+=(_,_)=>
        {
            if(find.Text.Trim() is not {Length:>0} term)return;
            int index=_visible.FindIndex(i=>(i.Name+" "+i.SourcePet+" "+i.CounterSourceLabel+" "+i.Search).Contains(term,StringComparison.OrdinalIgnoreCase));
            if(index>=0){_list.ClearSelected();_list.SelectedIndex=index;}
        };
        _list.Bounds=new(12,68,365,282);_list.ItemHeight=Font.Height+8;
        _list.HorizontalScrollbar=!groupsMode;
        _list.FontChanged+=(_,_)=>
        {
            _list.ItemHeight=_list.Font.Height+Math.Max(6,(int)Math.Round(8*UiScaling.Current));
            UpdateCounterListWidth();
        };
        _list.DrawItem+=DrawItem;
        _list.ToggleAt=ToggleGroupAt;
        _list.ToggleSelection=ToggleSelectedGroups;
        _list.SelectedIndexChanged+=(_,_)=>UpdateSelection();
        Controls.AddRange([find,_list,_note,_position]);
        void ButtonAt(string text,int y,Action action,bool move=false)
        {
            var b=new Button{Text=text,Bounds=new(388,y,94,28)};b.Click+=(_,_)=>action();Controls.Add(b);
            if(move)_moveButtons.Add(b);
        }
        if(!GroupsMode)ButtonAt("刷新队伍",34,()=>{ReadTeam();RefreshList();});
        ButtonAt("移到最前",68,()=>MoveSelection((int)_position.Minimum),move:true);
        ButtonAt("上移",104,()=>MoveSelection(MovableSelection().DefaultIfEmpty(1).Min()),move:true);
        ButtonAt("下移",140,()=>MoveSelection(MovableSelection().DefaultIfEmpty(-2).Min()+2),move:true);
        ButtonAt("移到最后",176,()=>MoveSelection(_visible.Count),move:true);
        var batch=new CheckBox{Text="批量选择",Bounds=new(388,212,94,24)};
        batch.CheckedChanged+=(_,_)=>_list.SelectionMode=batch.Checked?SelectionMode.MultiExtended:SelectionMode.One;
        Controls.Add(batch);Controls.Add(new Label{Text="当前列表第几位",Bounds=new(388,242,100,20)});
        ButtonAt("移至此位",298,()=>MoveSelection((int)_position.Value),move:true);
        ButtonAt("恢复默认",334,RestoreDefault);
        RefreshList();
    }
    internal List<string> SaveGroups()=>_groups.ToList();
    internal List<string> SaveCounters()=>BattleMarkOrder.SaveOrder(_counters.Select(i=>i.Key),
        _previousCounters.Where(k=>!BattleMarkOrder.IsBloodline(k)&&BattleMarkGroups.GroupOf(k)==BattleMarkGroups.Counters),false);
    internal List<string> Save(IReadOnlyList<string>? counters=null)=>BattleMarkGroups.Expand(_groups,counters??SaveCounters(),_previous);
    internal Dictionary<string,bool> SaveVisibility()=>BattleMarkGroups.CopyVisibility(_visibility);
    private static int IconSize(int rowHeight)=>Math.Min(rowHeight-4,Math.Max(18,(int)Math.Round(20*UiScaling.Current)));
    private static Rectangle CheckBounds(Rectangle row)
    {
        int size=IconSize(row.Height);
        return new(row.Left+6,row.Top+(row.Height-size)/2,size,size);
    }
    private bool ToggleGroupAt(MouseEventArgs e)
    {
        if(!GroupsMode||e.Button!=MouseButtons.Left)return false;
        int index=_list.IndexFromPoint(e.Location);
        if(index<0||index>=_visible.Count||!CheckBounds(_list.GetItemRectangle(index)).Contains(e.Location))return false;
        _list.Focus();
        if(e.Clicks>1)return true;
        if(_list.SelectionMode==SelectionMode.One)_list.SelectedIndex=index;
        else _list.SetSelected(index,true);
        _visibility=BattleMarkGroups.ToggleVisibility(_visibility,[_visible[index].Key]);
        _list.Invalidate(_list.GetItemRectangle(index));UpdateNote();return true;
    }
    private bool ToggleSelectedGroups()
    {
        if(!GroupsMode)return false;
        var keys=_list.SelectedIndices.Cast<int>().Where(i=>i>=0&&i<_visible.Count).Select(i=>_visible[i].Key).ToArray();
        if(keys.Length==0)return false;
        _visibility=BattleMarkGroups.ToggleVisibility(_visibility,keys);
        _list.Invalidate();UpdateNote();return true;
    }
    private void ReadTeam()
    {
        var team=_readTeam?.Invoke();_teamCount=team?.Count(p=>p.Slot is >=1 and <=6&&p.Species>0);
        _teamKeys=BattleMarkGroups.QuickItems(team);
    }
    private IEnumerable<int> MovableSelection() => _list.SelectedIndices.Cast<int>()
        .Where(i => i >= 0 && i < _visible.Count && (!GroupsMode || !BattleMarkGroups.IsPortraitStatusGroup(_visible[i].Key)));

    private void UpdateSelection()
    {
        int first = MovableSelection().DefaultIfEmpty(-1).Min();
        _position.Enabled = first >= 0;
        foreach (var button in _moveButtons) button.Enabled = _position.Enabled;
        if (first >= 0) _position.Value = Math.Clamp(first + 1, _position.Minimum, _position.Maximum);
        UpdateNote();
    }
    private void MoveSelection(int oneBased)
    {
        var indices=MovableSelection().Order().ToArray();if(indices.Length==0)return;
        var selected=indices.Select(i=>_visible[i].Key).ToArray();
        if(GroupsMode)_groups=BattleMarkGroups.InsertGroupSelection(_groups,indices,oneBased);
        else
        {
            var byKey=_counters.ToDictionary(i=>i.Key,StringComparer.Ordinal);
            var moved=BattleMarkGroups.InsertVisibleSelection(_counters.Select(i=>i.Key).ToArray(),
                _visible.Select(i=>i.Key).ToArray(),indices,oneBased);
            _counters.Clear();_counters.AddRange(moved.Select(k=>byKey[k]));
        }
        RefreshList(selected);
    }
    private void RestoreDefault()
    {
        if(GroupsMode)
        {
            _groups=BattleMarkGroups.Groups.Select(g=>g.Key).ToList();
            _visibility=BattleMarkGroups.RestoreVisibility(_visibility);
        }
        else
        {
            var defaults=BattleMarkGroups.CounterItems(null);
            var order=_quick&&_teamCount.HasValue?BattleMarkOrder.MergeSubset(_counters.Select(i=>i.Key),
                defaults.Where(i=>_teamKeys.Contains(i.Key)).Select(i=>i.Key)):defaults.Select(i=>i.Key).ToList();
            var byKey=_counters.ToDictionary(i=>i.Key,StringComparer.Ordinal);
            _counters.Clear();_counters.AddRange(order.Select(k=>byKey[k]));
        }
        RefreshList();
    }
    private void RefreshList(IReadOnlyList<string>? selected=null)
    {
        _list.BeginUpdate();
        try
        {
            _visible.Clear();
            if(GroupsMode)_visible.AddRange(_groups.Select(key=>new BattleMarkOrderItem(key,
                BattleMarkGroups.Groups.Single(g=>g.Key==key).Name,BattleDisplayCategory.OriginalIcons,"图标类型")));
            else _visible.AddRange(_counters.Where(i=>!_quick||!_teamCount.HasValue||_teamKeys.Contains(i.Key)));
            _list.Items.Clear();foreach(var item in _visible)_list.Items.Add(item);
            UpdateCounterListWidth();
            _position.Maximum=Math.Max(_position.Minimum,_visible.Count);
            if(selected is not null)
                for(int i=0;i<_visible.Count;i++)if(selected.Contains(_visible[i].Key))
                {if(_list.SelectionMode==SelectionMode.One){_list.SelectedIndex=i;break;}_list.SetSelected(i,true);}
            if(_list.SelectedIndex<0&&_visible.Count>0)_list.SelectedIndex=0;
            UpdateSelection();
        }
        finally{_list.EndUpdate();}
    }
    private void UpdateCounterListWidth()
    {
        if(GroupsMode)return;
        int textWidth=0;
        for(int i=0;i<_visible.Count;i++)
            textWidth=Math.Max(textWidth,TextRenderer.MeasureText($"{i+1}. {_visible[i]}",_list.Font).Width);
        _list.HorizontalExtent=6+IconSize(_list.ItemHeight)+6+textWidth;
    }
    private void UpdateNote()
    {
        if(GroupsMode&&_list.SelectedItem is BattleMarkOrderItem item&&item.Key!=BattleMarkGroups.Counters)
        {
            string placement=BattleMarkGroups.IsPortraitStatusGroup(item.Key)?"（固定在头像左上角，可切换显示）":"（内部固定，可整组移动）";
            _note.Text=item.Name+placement+"\n"+string.Join("、",BattleMarkGroups.FixedNames(item.Key));return;
        }
        _note.Text=GroupsMode?"勾选或空格切换所选组；隐藏不会删除排序项。\n天机计数内部顺序在独立页签调整，应用后才保存。"
            :_quick&&!_teamCount.HasValue?"尚未读取背包，暂显示全部计数；打开背包后刷新队伍。"
            :$"天机计数 {_visible.Count} 项。批量模式用 Ctrl／Shift 多选。\n输入位置指当前列表中整组选中项的起始位置。";
    }
    private void DrawItem(object? sender,DrawItemEventArgs e)
    {
        if(e.Index<0||e.Index>=_visible.Count)return;e.DrawBackground();var item=_visible[e.Index];
        int left=e.Bounds.Left+6;
        if(GroupsMode)
        {
            var check=CheckBounds(e.Bounds);
            var state=BattleMarkGroups.GroupVisible(item.Key,_visibility)
                ?System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal:System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal;
            var glyph=CheckBoxRenderer.GetGlyphSize(e.Graphics,state);
            CheckBoxRenderer.DrawCheckBox(e.Graphics,new Point(check.Left+(check.Width-glyph.Width)/2,check.Top+(check.Height-glyph.Height)/2),state);
            left=check.Right+6;
        }
        int size=IconSize(e.Bounds.Height);
        var box=new Rectangle(left,e.Bounds.Top+(e.Bounds.Height-size)/2,size,size);
        string iconKey=GroupsMode?BattleMarkGroups.Groups.Single(g=>g.Key==item.Key).RepresentativeIconKey:item.Key;
        if(!_images.TryGetValue(iconKey,out var image))
        {
            image=null;if(BattleMarkOrder.IconPath(iconKey)is{} file)
            {
                if(MarkIconImages.TryLoad(file,out var mark))
                    image=mark is null?null:new Bitmap(mark); // 本窗独立副本，关闭不释放主卡共享图。
                else
                try{using var stream=File.OpenRead(Path.Combine(AppContext.BaseDirectory,file));using var decoded=Image.FromStream(stream);image=new Bitmap(decoded);}
                catch(IOException){}catch(ArgumentException){}
            }
            _images[iconKey]=image;
        }
        if(image is not null)e.Graphics.DrawImage(image,box);left=box.Right+6;
        string text=$"{e.Index+1}. "+(GroupsMode?item.Name+(BattleMarkGroups.IsPortraitStatusGroup(item.Key)?" · 固定在头像"
            :item.Key==BattleMarkGroups.Counters?" · 内部可排序":" · 内部固定"):item.ToString());
        if(GroupsMode&&!BattleMarkGroups.GroupVisible(item.Key,_visibility))text+=" · 已隐藏";
        int rowWidth=GroupsMode?e.Bounds.Width:Math.Max(e.Bounds.Width,_list.HorizontalExtent);
        TextRenderer.DrawText(e.Graphics,text,e.Font,new Rectangle(left,e.Bounds.Top,e.Bounds.Left+rowWidth-left,e.Bounds.Height),e.ForeColor,
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        e.DrawFocusRectangle();
    }
    protected override void Dispose(bool disposing)
    {if(disposing){foreach(var image in _images.Values)image?.Dispose();_images.Clear();}base.Dispose(disposing);}

    private sealed class CheckOrderListBox : ListBox
    {
        internal Func<MouseEventArgs,bool>? ToggleAt;
        internal Func<bool>? ToggleSelection;
        protected override void OnMouseDown(MouseEventArgs e)
        {if(ToggleAt?.Invoke(e)==true)return;base.OnMouseDown(e);}
        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {if(keyData==Keys.Space&&ToggleSelection?.Invoke()==true)return true;return base.ProcessCmdKey(ref msg,keyData);}
    }
}
