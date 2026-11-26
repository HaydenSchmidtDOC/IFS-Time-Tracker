
using System.Windows.Forms;
using WpfMedia = System.Windows.Media;
using Drawing = System.Drawing;

namespace TimeTracker.App.UI;

/// <summary>Paints the WinForms tray/pill context menu with the current theme tokens, read at
/// paint time so a theme change applies the next time the menu opens.</summary>
public sealed class ThemedMenuRenderer() : ToolStripProfessionalRenderer(new Colors())
{
    public static Drawing.Color Token(string key)
        => System.Windows.Application.Current.TryFindResource(key) is WpfMedia.SolidColorBrush b
            ? Drawing.Color.FromArgb(b.Color.A, b.Color.R, b.Color.G, b.Color.B)
            : Drawing.SystemColors.Control;

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = Token(e.Item.Enabled ? "Text" : "TextFaint");
        base.OnRenderItemText(e);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Token("TextDim");
        base.OnRenderArrow(e);
    }

    private sealed class Colors : ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => Token("Surface");
        public override Drawing.Color ImageMarginGradientBegin => Token("Surface");
        public override Drawing.Color ImageMarginGradientMiddle => Token("Surface");
        public override Drawing.Color ImageMarginGradientEnd => Token("Surface");
        public override Drawing.Color MenuBorder => Token("BorderStrong");
        public override Drawing.Color MenuItemBorder => Token("Surface3");
        public override Drawing.Color MenuItemSelected => Token("Surface3");
        public override Drawing.Color MenuItemSelectedGradientBegin => Token("Surface3");
        public override Drawing.Color MenuItemSelectedGradientEnd => Token("Surface3");
        public override Drawing.Color SeparatorDark => Token("Border");
        public override Drawing.Color SeparatorLight => Token("Border");
    }
}
