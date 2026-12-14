using System;
using SummerSync.Unity.Ui;
using UnityEngine;

namespace SummerSync.Unity.World
{
    internal sealed partial class RadioSync
    {
        private const int Page = 7;
        private int selected;
        public bool IsOpen { get; private set; }

        public void InputFrame(bool busy)
        {
            if (busy || !found || dial == null)
            {
                IsOpen = false;
                return;
            }

            if (Input.GetKeyDown(KeyCode.Insert))
            {
                IsOpen = !IsOpen;
                if (track >= 0) selected = track;
                return;
            }
            if (!IsOpen) return;
            int count = library.Lengths.Length;
            if (Input.GetKeyDown(KeyCode.Escape)) IsOpen = false;
            else if (Input.GetKeyDown(KeyCode.UpArrow)) selected = (selected + count - 1) % count;
            else if (Input.GetKeyDown(KeyCode.DownArrow)) selected = (selected + 1) % count;
            else if (Input.GetKeyDown(KeyCode.PageUp)) selected = Math.Max(0, selected - Page);
            else if (Input.GetKeyDown(KeyCode.PageDown)) selected = Math.Min(count - 1, selected + Page);
            else if (Input.GetKeyDown(KeyCode.C)) ToggleCustom();
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter))
            {
                if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) ForceSelected();
                else Tune(selected);
            }
        }

        private void ToggleCustom()
        {
            customEnabled = !customEnabled;
            PlayerPrefs.SetInt(CustomKey, customEnabled ? 1 : 0);
            PlayerPrefs.Save();
        }

        private void ForceSelected()
        {
            dial.Force(selected, BroadcastTime);
            IsOpen = false;
        }

        private void Tune(int index)
        {
            selected = index;
            if (forced || !customEnabled) return;
            dial.Select(car, index, BroadcastTime);
            IsOpen = false;
        }

        public void DrawMenu()
        {
            if (!IsOpen || dial == null) return;
            float width = Mathf.Min(Screen.width - Ui.Ui.U(24), Ui.Ui.U(840));
            float height = Mathf.Min(Screen.height - Ui.Ui.U(24), Ui.Ui.U(610));
            int count = library.Lengths.Length;
            var box = new Rect((Screen.width - width) / 2, (Screen.height - height) / 2, width, height);
            Rect body = Ui.Ui.Window(box, Ui.Ui.Of(forced ? "Playing for everyone" : car == 0 ? "Lake Radio" : "Car radio"), Ui.Ui.Of((selected + 1) + " / " + count));
            float row = body.height / (Page + 4);
            string now = "Game radio";
            if (track >= 0)
            {
                string state = library.Status(track);
                string timer = Clock(position) + " / " + Clock(library.Lengths[track] / 1000f);
                now = (state.Length == 0 ? timer : state) + "   " + library.Title(track);
            }
            Ui.Ui.Cell(new Rect(body.x, body.y, body.width, row), Ui.Ui.Of(now), UiColors.Yellow);
            int first = selected / Page * Page;
            for (int i = first; i < Math.Min(count, first + Page); i++)
            {
                Rect line = new Rect(body.x, body.y + row * (i - first + 1), body.width, row);
                if (i == selected) Ui.Ui.Fill(line, UiColors.MaroonLight);
                else if (i % 2 == 0) Ui.Ui.Fill(line, UiColors.RowShade);
                string label = (i == selected ? ">  " : "    ") + (i + 1).ToString("00") + "    " + library.Title(i);
                Ui.Ui.Cell(line, Ui.Ui.Of(label), i == track ? UiColors.Yellow : UiColors.White);
                if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && line.Contains(Event.current.mousePosition))
                {
                    Event.current.Use();
                    Tune(i);
                    return;
                }
            }
            if (Ui.Ui.Button(new Rect(body.x, body.yMax - 3 * row, body.width, row),
                customEnabled ? "Turn off custom songs [C]" : "Turn on custom songs [C]")) ToggleCustom();
            if (Ui.Ui.Button(new Rect(body.x, body.yMax - 2 * row, body.width, row),
                "Force song for everyone [Ctrl+Enter]", true, UiButton.Main)) ForceSelected();
            string hint = forced ? "After this track: " + (customEnabled ? "custom songs" : "game radio")
                : customEnabled ? "Enter: play" : "Group songs still play";
            Ui.Ui.Cell(new Rect(body.x, body.yMax - row, body.width, row),
                Ui.Ui.Of("Up / Down    PgUp / PgDn    " + hint + "    Insert: close"), UiColors.Muted);
        }
    }
}
