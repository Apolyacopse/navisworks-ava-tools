using System;
using System.Drawing;
using System.Windows.Forms;

namespace AvaTools.CategoryParameterExport.Plugin
{
    /// <summary>
    /// Design Sync WinForms styling - C# port of Design Sync\revit\winforms_style.py and the tokens in
    /// design_tokens.py (keep the hex values in sync if the corporate palette changes).
    /// Contrast (WCAG 2.1 AA): white on #C70D19 6.00:1, #202020 on white 16.29:1, #595959 on white 7.00:1,
    /// #595959 on #FAFAFA 6.7:1, #202020 on #FBECED 14.2:1, #595959 on #FBECED 6.1:1, #71717A (switch off track, empty check ring) on white 4.8:1 (non-text 3:1 met),
    /// #71717A (disabled button text) on #EFEFF1 4.2:1, white on #AB0C16 (primary under the mouse) 7.5:1, white on #8F0A12 (pressed) 9.5:1, #8F0A12 on #FBE4E4 (panel warning) 7.8:1.
    /// </summary>
    internal static class DsStyle
    {
        public const string FontFamily = "Tahoma";

        public static readonly Color Brand50 = Color.FromArgb(0xFB, 0xEC, 0xED);    // BRAND_50: selected card fill
        public static readonly Color Brand400 = Color.FromArgb(0xD4, 0x47, 0x50);   // BRAND_400 = COLOR_FOCUS_RING
        public static readonly Color Brand500 = Color.FromArgb(0xC7, 0x0D, 0x19);   // corporate red
        public static readonly Color Brand600 = Color.FromArgb(0xAB, 0x0C, 0x16);   // BRAND_600: primary button under the mouse
        public static readonly Color Brand700 = Color.FromArgb(0x8F, 0x0A, 0x12);   // BRAND_700 = DANGER_700: pressed; warning text
        public static readonly Color Danger100 = Color.FromArgb(0xFB, 0xE4, 0xE4);  // DANGER_100: warning band of the panel
        public static readonly Color Success100 = Color.FromArgb(0xE6, 0xF4, 0xEA); // SUCCESS_100 = the workbook's PASS tint
        public static readonly Color Warning100 = Color.FromArgb(0xFF, 0xF3, 0xCD); // WARNING_100 = the workbook's REVIEW tint
        public static readonly Color Neutral0 = Color.FromArgb(0xFF, 0xFF, 0xFF);
        public static readonly Color Neutral50 = Color.FromArgb(0xFA, 0xFA, 0xFA);  // NEUTRAL_50 = COLOR_BG_SUBTLE (header, footer, disabled card)
        public static readonly Color Neutral100 = Color.FromArgb(0xEF, 0xEF, 0xF1); // NEUTRAL_100: pictogram fill
        public static readonly Color Neutral200 = Color.FromArgb(0xE2, 0xE2, 0xE5);
        public static readonly Color Neutral300 = Color.FromArgb(0xD0, 0xD0, 0xD0); // corporate border grey
        public static readonly Color Neutral400 = Color.FromArgb(0x9D, 0x9D, 0xA6); // NEUTRAL_400: hover border, disabled icon
        public static readonly Color Neutral500 = Color.FromArgb(0x71, 0x71, 0x7A); // NEUTRAL_500: switch off track, disabled text
        public static readonly Color Text = Color.FromArgb(0x20, 0x20, 0x20);       // corporate body text
        public static readonly Color TextMuted = Color.FromArgb(0x59, 0x59, 0x59);  // corporate secondary text

        // design_tokens.py spacing (4 px base) and radii, in pixels at 96 dpi - scale with DsDraw.Px.
        public const int Space1 = 4, Space2 = 8, Space3 = 12, Space4 = 16, Space5 = 20, Space6 = 24;
        public const int RadiusSm = 4, RadiusMd = 6;

        /// <summary>Body type: Tahoma 9 (windows, the panel, lists).</summary>
        public static Font BodyFont() { return new Font(FontFamily, 9f); }

        /// <summary>Section heading type: Tahoma 9.75 bold (the family's heading bundle).</summary>
        public static Font HeadingFont() { return new Font(FontFamily, 9.75f, FontStyle.Bold); }

        /// <summary>Body type in bold: Tahoma 9 bold - the buttons and the section number (card titles and the chosen segment take the control font in bold, the same bundle).</summary>
        public static Font StrongFont() { return new Font(FontFamily, 9f, FontStyle.Bold); }

        /// <summary>Base window chrome: brand font, white background, body text colour.</summary>
        public static void Form(Form form)
        {
            form.Font = BodyFont();
            form.BackColor = Neutral0;
            form.ForeColor = Text;
            try
            {
                // AVA Tools logo in the title bar (Images\AvaTools.ico next to the plugin DLL).
                string ico = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(DsStyle).Assembly.Location) ?? "", "Images", "AvaTools.ico");
                if (System.IO.File.Exists(ico)) { form.Icon = new Icon(ico); form.ShowIcon = true; }
            }
            catch
            {
                // a missing icon must never stop a dialog
            }
        }

        /// <summary>Main action: corporate red, white bold text, flat (winforms_style 'primary'). A <see cref="DsButton"/> draws itself (rounded, states).</summary>
        public static Button Primary(Button b)
        {
            var ds = b as DsButton;
            if (ds != null) { ds.Kind = DsButtonKind.Primary; return b; }
            Base(b);
            b.FlatAppearance.BorderSize = 0;
            Action paint = () =>
            {
                // Disabled: neutral fill, so the system's grey disabled text stays readable.
                b.BackColor = b.Enabled ? Brand500 : Neutral200;
                b.ForeColor = Neutral0;
            };
            paint();
            b.EnabledChanged += (s, e) => paint();
            return b;
        }

        /// <summary>Other actions: white, body text, thin grey border (winforms_style 'secondary').</summary>
        public static Button Secondary(Button b)
        {
            var ds = b as DsButton;
            if (ds != null) { ds.Kind = DsButtonKind.Secondary; return b; }
            Base(b);
            b.BackColor = Neutral0;
            b.ForeColor = Text;
            b.FlatAppearance.BorderSize = 1;
            b.FlatAppearance.BorderColor = Neutral300;
            return b;
        }

        private static void Base(Button b)
        {
            b.FlatStyle = FlatStyle.Flat;
            b.Font = StrongFont();
            b.Cursor = Cursors.Hand;
            b.UseVisualStyleBackColor = false;
            if (b.MinimumSize.Height < 32) b.MinimumSize = new Size(b.MinimumSize.Width, 32);
        }
    }
}
