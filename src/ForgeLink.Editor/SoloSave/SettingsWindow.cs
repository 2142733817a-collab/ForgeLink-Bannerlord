using System;
using static System.IntPtr;
using static ForgeLink.Editor.SoloSave.Qt;

namespace ForgeLink.Editor.SoloSave
{
    internal sealed class SettingsWindow
    {
        internal const string Id = "ForgeLink.SoloSave.";
        internal const int Ok = 0x400, Cancel = 0x400000;
        private const int Waiting = -1;
        private string lastStatus;
        private bool? wasLocked;

        private static IntPtr Named(IntPtr obj, string id)
        {
            Set(obj, Id + id, SetName);
            return obj;
        }

        internal static IntPtr Part(IntPtr parent, string type, string id)
        {
            IntPtr child = Child(parent, type, Id + id);
            if (child == Zero) throw new InvalidOperationException("缺少保存设置控件 " + id);
            return child;
        }

        private static IntPtr CheckBox(IntPtr parent, string id, string label, string tip)
        {
            var item = Named(Create(mem => NewCheck(mem, parent)), id);
            Set(item, UiLanguage.T(label), ButtonText);
            Set(item, UiLanguage.T(tip), Tooltip);
            return item;
        }

        private static void Spin(IntPtr parent, IntPtr form, string id, string label, string unit, int maximum)
        {
            var field = Named(Create(mem => NewSpin(mem, parent)), id);
            Range(field, 1, maximum);
            Set(field, " " + UiLanguage.T(unit), Suffix);
            Set(form, UiLanguage.T(label), (IntPtr obj, ref IntPtr text) => AddRow(obj, ref text, field));
        }

        private static IntPtr Note(IntPtr parent, IntPtr box, string id, string text)
        {
            var label = Named(Create(mem => NewLabel(mem, parent, 0)), id);
            TextFormat(label, 0); // Qt::PlainText, including scene names and status.
            WordWrap(label, true);
            Set(label, UiLanguage.T(text), LabelText);
            Add(box, label);
            return label;
        }

        private static IntPtr MakeDialog(IntPtr root, Settings current)
        {
            var dialog = Named(Create(mem => NewDialog(mem, root, 0)), "Dialog");
            try
            {
                Set(dialog, UiLanguage.T("保存设置"), SetTitle);
                MinimumWidth(dialog, 384);
                QtCaption.UseUiFont(dialog);
                var box = Create(mem => NewVBox(mem, dialog));
                Margins(box, 18, 16, 18, 14);
                Spacing(box, 12);

                Note(dialog, box, "LanguageHint", "界面语言（重启编辑器后生效）");
                Add(box, Named(LanguageBox(dialog), "Language"));
                var enabled = CheckBox(dialog, "Enabled", "启用自动保存", "自动保存已命名的场景。新场景请先手动保存一次。");
                Add(box, enabled);
                var options = Named(Create(mem => NewWidget(mem, dialog, 0)), "Options");
                var form = Create(mem => NewForm(mem, options));
                Margins(form, 18, 0, 0, 0);
                HorizontalSpacing(form, 20);
                VerticalSpacing(form, 10);
                FieldGrowth(form, 2);
                Spin(options, form, "Minutes", "保存间隔", "分钟", Settings.MaxMinutes);
                Spin(options, form, "Idle", "停止操作后等待", "秒", Settings.MaxIdle);
                AddRow(form, CheckBox(options, "Quiet", "隐藏自动保存进度条", "仅影响自动保存。手动保存及错误提示保持原样。"));
                AddRow(form, CheckBox(options, "Backup", "保留上一次保存的备份", "每张地图保留一份场景和编辑数据。\n位置为 ForgeTools\\AutoSave\\Backups。"));
                Add(box, options);
                Connect(enabled, "toggled(bool)", options, "setEnabled(bool)");
                Note(dialog, box, "Hint", "");
                Note(dialog, box, "Status", "");
                var buttons = Named(Create(mem => NewButtons(mem, Ok | Cancel, dialog)), "Buttons");
                var ok = Button(buttons, Ok);
                Set(ok, UiLanguage.T("确定"), ButtonText);
                SetDefault(ok, true);
                Set(Button(buttons, Cancel), UiLanguage.T("取消"), ButtonText);
                Connect(buttons, "accepted()", dialog, "accept()");
                Connect(buttons, "rejected()", dialog, "reject()");
                Add(box, buttons);
                Fill(dialog, current);
                return dialog;
            }
            catch { Retire(dialog); throw; }
        }

        private static void Fill(IntPtr dialog, Settings value)
        {
            var options = Part(dialog, "QWidget", "Options");
            SetCurrentIndex(Part(dialog, "QComboBox", "Language"), UiLanguage.Selection);
            SetChecked(Part(dialog, "QCheckBox", "Enabled"), value.Enabled);
            SetEnabled(options, value.Enabled);
            SetValue(Part(options, "QSpinBox", "Minutes"), value.Minutes);
            SetValue(Part(options, "QSpinBox", "Idle"), value.IdleSeconds);
            SetChecked(Part(options, "QCheckBox", "Quiet"), value.Quiet);
            SetChecked(Part(options, "QCheckBox", "Backup"), value.Backup);
            // QDialog changes this to Accepted (1) or Rejected (0). A distinct
            // sentinel also handles a full open/cancel between two editor ticks.
            SetResult(dialog, Waiting);
        }

        private static Settings Read(IntPtr dialog)
        {
            var options = Part(dialog, "QWidget", "Options");
            return new Settings(Checked(Part(dialog, "QCheckBox", "Enabled")), Value(Part(options, "QSpinBox", "Minutes")),
                Value(Part(options, "QSpinBox", "Idle")), Checked(Part(options, "QCheckBox", "Quiet")),
                Checked(Part(options, "QCheckBox", "Backup")));
        }

        private static IntPtr Install(IntPtr root, IntPtr bar, Settings current)
        {
            var actions = Actions(bar);
            int help = HelpIndex(actions);
            if (help < 0) return Zero;
            var dialog = MakeDialog(root, current);
            IntPtr action = Zero;
            try
            {
                Set(bar, UiLanguage.T("保存设置"), (IntPtr obj, ref IntPtr text) => action = AddAction(obj, ref text));
                if (action == Zero) throw new InvalidOperationException("无法添加保存设置菜单");
                Named(action, "Action");
                if (help + 1 < actions.Count) InsertAction(bar, actions[help + 1], action);
                Set(action, UiLanguage.T("设置自动保存间隔、空闲时间和备份"), StatusTip);
                Connect(action, "triggered(bool)", dialog, "open()");
                return dialog;
            }
            catch { Retire(dialog); Remove(bar, action); throw; }
        }

        private static void SetMode(IntPtr dialog, Settings current, bool locked)
        {
            // Reset the result on transitions, including OK pressed in the
            // same frame as a connection. Never commit a forced checkbox.
            Fill(dialog, current);
            var on = Part(dialog, "QCheckBox", "Enabled");
            var options = Part(dialog, "QWidget", "Options");
            Set(on, UiLanguage.T(locked ? "联机自动保存（强制开启）" : "启用自动保存"), ButtonText);
            Set(on, UiLanguage.T(locked ? "联机保存由 ForgeTools 管理，退出联机后可以修改单机设置。" :
                "自动保存已命名的场景。新场景请先手动保存一次。"), Tooltip);
            SetChecked(on, locked || current.Enabled);
            SetEnabled(on, !locked);
            SetEnabled(options, !locked && current.Enabled);
            SetVisible(options, !locked);
            Set(Part(dialog, "QLabel", "Hint"), UiLanguage.T(locked ? "联机保存已锁定，断开后恢复单机设置。" :
                "停下操作后再保存。大场景可能短暂停顿。"), LabelText);
            SetVisible(Button(Part(dialog, "QDialogButtonBox", "Buttons"), Cancel), !locked);
        }

        // The Qt event loop handles opening, Enter, Esc and X, even when the
        // viewport has stopped ticking. Only a confirmed result commits changes.
        internal bool Tick(IntPtr root, IntPtr bar, Settings current, string status, Action<Settings> commit,
            SaveMode mode = SaveMode.Solo)
        {
            var action = Child(bar, "QAction", Id + "Action");
            var dialog = Child(root, "QDialog", Id + "Dialog");
            if (action == Zero || dialog == Zero)
            {
                Remove(bar, action);
                Retire(dialog);
                dialog = Install(root, bar, current);
                lastStatus = null;
                wasLocked = null;
                if (dialog == Zero) return true;
            }
            bool locked = mode != SaveMode.Solo;
            if (wasLocked != locked)
            {
                SetMode(dialog, current, locked);
                wasLocked = locked;
            }
            if (locked) status = SaveModes.Describe(mode);
            if (lastStatus != status)
            {
                Set(Part(dialog, "QLabel", "Status"), UiLanguage.T(status), LabelText);
                lastStatus = status;
            }
            if (Visible(dialog)) return true;
            int result = Result(dialog);
            if (result != Waiting)
            {
                if (locked)
                {
                    if (result == 1) UiLanguage.Save(CurrentIndex(Part(dialog, "QComboBox", "Language")));
                    SetCurrentIndex(Part(dialog, "QComboBox", "Language"), UiLanguage.Selection);
                    SetResult(dialog, Waiting);
                    return true;
                }
                bool accepted = result == 1;
                Settings next = accepted ? Read(dialog) : current;
                try
                {
                    if (accepted)
                    {
                        commit(next);
                        UiLanguage.Save(CurrentIndex(Part(dialog, "QComboBox", "Language")));
                    }
                }
                catch { Fill(dialog, current); throw; }
                Fill(dialog, next);
                return true;
            }
            return false;
        }

        private static void Retire(IntPtr dialog)
        {
            if (dialog == Zero) return;
            Set(dialog, "", SetName);
            Hide(dialog);
            DeleteLater(dialog);
        }

        private static void Remove(IntPtr bar, IntPtr action)
        {
            if (action == Zero) return;
            Set(action, "", SetName);
            RemoveAction(bar, action);
            DeleteLater(action);
        }

        internal void Close(IntPtr root, IntPtr bar)
        {
            Remove(bar, Child(bar, "QAction", Id + "Action"));
            Retire(Child(root, "QDialog", Id + "Dialog"));
            lastStatus = null;
            wasLocked = null;
        }
    }
}
