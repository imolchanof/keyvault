using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace KeyVault
{
    internal sealed class EditValues
    {
        private readonly Panel list;
        private readonly string label;
        private readonly bool secret;
        private readonly CheckBox reveal;
        private readonly List<TextBox> inputs = new List<TextBox>();

        internal EditValues(Form form, string label, string addCaption, int y, bool secret, IEnumerable<string> values)
        {
            this.label = label;
            this.secret = secret;
            Ui.Label(form, label, 26, y, 130, 28);
            list = Ui.Place(form, new Panel { AutoScroll = true }, 26, y + 34, 434, 72);
            Ui.Button(form, addCaption, 296, y, 164, () => Add("", true));
            if (secret)
            {
                reveal = Ui.Place(form, new CheckBox { Text = "Показать" }, 162, y, 128, 28);
                reveal.CheckedChanged += (sender, args) =>
                {
                    foreach (var input in inputs)
                        input.UseSystemPasswordChar = !reveal.Checked;
                };
            }
            foreach (string value in values.DefaultIfEmpty(""))
                Add(value, false);
        }

        internal IEnumerable<string> Values { get { return inputs.Select(input => input.Text); } }

        private void Add(string value, bool focus)
        {
            list.AutoScrollPosition = System.Drawing.Point.Empty;
            var row = Ui.Place(list, new Panel(), 0, inputs.Count * 36, 412, 36);
            TextBox input = secret ? new SecretInput { UseSystemPasswordChar = !reveal.Checked } : new TextBox();
            input.BackColor = Ui.Surface;
            input.ForeColor = Ui.Ink;
            input.BorderStyle = BorderStyle.FixedSingle;
            input.Text = value;
            Ui.Place(row, input, 0, 6, 368, 27);
            var remove = Ui.Button(row, "×", 374, 1, 38, () => Remove(row, input));
            remove.AccessibleName = "Удалить значение";
            inputs.Add(input);
            NumberFields();
            if (focus)
            {
                list.ScrollControlIntoView(row);
                input.Focus();
            }
        }

        private void Remove(Panel row, TextBox input)
        {
            if (inputs.Count == 1)
            {
                input.Clear();
                return;
            }
            list.AutoScrollPosition = System.Drawing.Point.Empty;
            inputs.Remove(input);
            row.Dispose();
            for (int i = 0; i < inputs.Count; i++)
                inputs[i].Parent.Top = i * 36;
            NumberFields();
        }

        private void NumberFields()
        {
            for (int i = 0; i < inputs.Count; i++)
                inputs[i].AccessibleName = i == 0 ? label : label + " " + (i + 1);
        }
    }
}
