using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace WecStudio
{
    // A collapsible strip for observations made while a trial runs. It never blocks the chart and never stops acquisition.
    internal sealed class NotesPanel : Panel
    {
        readonly TextBox input=new TextBox();readonly Button mark,save;readonly ListBox list=new ListBox();readonly Label hint=new Label();
        readonly ToolTip tips=new ToolTip();
        TrialNotes.Draft draft;List<TrialNote> notes=new List<TrialNote>();string trial;
        // Supplies the live reference at the moment of marking, all from one read: row, sample second and how long ago it arrived.
        internal struct Reference{internal long Row;internal double Second,Since;}
        internal Func<Reference> MarkReference;internal Func<double> Elapsed;
        internal bool HasUnsavedDraft{get{return draft!=null&&!String.IsNullOrWhiteSpace(draft.Note.Text)||draft!=null&&draft.Bound;}}
        internal IReadOnlyList<TrialNote> Notes{get{return notes.AsReadOnly();}}

        internal NotesPanel()
        {
            Dock=DockStyle.Bottom;Height=0;Visible=false;BackColor=BenchUi.Panel;Padding=new Padding(12,8,12,8);
            var row=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Margin=Padding.Empty};
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));Controls.Add(row);
            mark=BenchUi.Button("记下此刻 (F8)",()=>MarkNow());mark.Name="noteMark";row.Controls.Add(mark,0,0);
            input.Multiline=true;input.Height=62;input.Font=BenchUi.Body;input.BackColor=BenchUi.Deep;input.ForeColor=BenchUi.Ink;input.BorderStyle=BorderStyle.FixedSingle;
            input.Name="noteInput";row.Controls.Add(input,1,0);
            var actions=new FlowLayoutPanel{FlowDirection=FlowDirection.TopDown,AutoSize=true,WrapContents=false,Anchor=AnchorStyles.Top|AnchorStyles.Right};save=BenchUi.Button("保存 (Ctrl+Enter)",()=>Commit(),true);
            save.Name="noteSave";actions.Controls.Add(save);row.Controls.Add(actions,2,0);
            // A second row shows what has been written and the state of the draft.
            var foot=new TableLayoutPanel{Dock=DockStyle.Bottom,AutoSize=true,ColumnCount=2,Margin=new Padding(0,6,0,0)};
            foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));foot.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            list.Height=76;list.Name="noteList";list.HorizontalScrollbar=true;list.Font=BenchUi.Small;list.BackColor=BenchUi.Paper;list.ForeColor=BenchUi.Ink;list.BorderStyle=BorderStyle.FixedSingle;list.Dock=DockStyle.Fill;
            foot.Controls.Add(list,0,0);hint.AutoSize=true;hint.ForeColor=BenchUi.Muted;hint.Margin=new Padding(8,0,0,0);hint.Dock=DockStyle.None;hint.Anchor=AnchorStyles.Right;foot.Controls.Add(hint,1,0);
            // The editor and the log stack inside one column so the strip stays one row tall.
            var stack=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=Padding.Empty};
            stack.RowStyles.Add(new RowStyle(SizeType.Percent,100));stack.RowStyles.Add(new RowStyle(SizeType.Absolute,80));Controls.Clear();
            stack.Controls.Add(row,0,0);stack.Controls.Add(foot,0,1);Controls.Add(stack);
            input.KeyDown+=delegate(object s,KeyEventArgs e){if(e.Control&&e.KeyCode==Keys.Enter){Commit();e.SuppressKeyPress=true;e.Handled=true;}};
            tips.SetToolTip(mark,"先锁定发生问题的时刻，再慢慢写字。重复按 F8 不会改动已锁定的时刻。");
            tips.SetToolTip(save,"写入本试次的记录文件。保存失败时文字和时刻都保留，可重试。");
        }
        internal void Open(string trialPath,Action<Exception> reportError)
        {
            if(trial!=trialPath){trial=trialPath;draft=null;list.Items.Clear();}
            if(trial!=null){try{notes=TrialNotes.Load(trial);}catch(Exception e){notes=new List<TrialNote>();if(reportError!=null)reportError(e);}}
            else notes=new List<TrialNote>();
            RefreshList();Visible=true;Height=170;input.Focus();UpdateHint();
        }
        internal void Close(){Visible=false;Height=0;}
        internal void MarkNow()
        {
            // A second press keeps the first mark: the moment of the event is what matters, not when the typing stopped.
            if(draft!=null&&draft.Trial==trial)return;
            var r=MarkReference==null?default(Reference):MarkReference();
            draft=TrialNotes.Draft.Mark(trial,DateTimeOffset.Now,Elapsed==null?0:Elapsed(),r.Row,r.Second,r.Since);UpdateHint();
        }
        void Commit()
        {
            if(draft==null)MarkNow();
            string text=input.Text.Trim();if(text.Length==0){MessageBox.Show(this,"请先写下看到的问题。","实验记录");input.Focus();return;}
            if(text.Length>TrialNotes.MaxText){MessageBox.Show(this,"这条记录超过 "+TrialNotes.MaxText+" 个字符，请精简或分成两条。","实验记录");return;}
            try
            {
                if(draft.Trial!=trial)throw new InvalidOperationException("这条草稿属于另一个试次。请先保存或放弃它。");
                draft.Note.Text=text;draft.Bind(DateTimeOffset.Now);
                var next=notes.Concat(new[]{draft.Note}).ToList();TrialNotes.Save(trial,next);notes=next;   // only after the file is on disk
                draft=null;input.Clear();RefreshList();UpdateHint();input.Focus();
            }
            catch(Exception e){MessageBox.Show(this,"没有保存成功，文字和时刻都还在，可以重试。\n\n"+e.Message,"实验记录未保存",MessageBoxButtons.OK,MessageBoxIcon.Information);}
        }
        void RefreshList()
        {
            list.BeginUpdate();list.Items.Clear();
            foreach(var n in notes.OrderByDescending(x=>x.Marked))
                list.Items.Add(n.Marked.ToString("HH:mm:ss.fff")+"   "+(n.SampleRow>0?"第 "+n.SampleRow+" 行 · "+n.SampleSecond.ToString("0.000")+" s":"尚无样本")+"   "+FirstLine(n.Text));
            list.EndUpdate();
        }
        static string FirstLine(string s){int i=s.IndexOf('\n');return i<0?s:s.Substring(0,i)+" …";}
        void UpdateHint()
        {
            if(draft==null)hint.Text="按 F8 锁定发生时刻，然后写字。";
            else hint.Text="已锁定 "+draft.Note.Marked.ToString("HH:mm:ss.fff")+(draft.Note.SampleRow>0?"（样本第 "+draft.Note.SampleRow+" 行 · "+draft.Note.SampleSecond.ToString("0.000")+" s）":"（尚无样本）");
        }
        // Before the workbench leaves a trial, anything not yet written must be saved or dropped on purpose.
        internal bool Resolve()
        {
            if(draft==null)return true;
            if(String.IsNullOrWhiteSpace(input.Text)){draft=null;UpdateHint();return true;}
            var r=MessageBox.Show(this,"有一条写了文字但还没保存的记录。现在保存它吗？","实验记录",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
            if(r==DialogResult.Cancel)return false;
            if(r==DialogResult.Yes){Commit();return draft==null;}
            draft=null;input.Clear();UpdateHint();return true;
        }
    }
}
