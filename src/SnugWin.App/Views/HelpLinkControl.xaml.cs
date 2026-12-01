using System.Linq;
using System.Windows;
using System.Windows.Media;
using SnugWin.Core.Remote;

namespace SnugWin.App.Views;

public partial class HelpLinkControl : System.Windows.Controls.UserControl
{
    public sealed record ReasonRow(Geometry IconGeometry, string Title, string Detail);

    private static readonly Geometry PowerIcon = Freeze("M8,2.5 L8,7.5 M4.8,4.3 A5.2,5.2 0 1 0 11.2,4.3");
    private static readonly Geometry LinkIcon = Freeze("M6.5,9.5 L9.5,6.5 M5,7.5 L3.8,8.7 A2.6,2.6 0 0 0 7.5,12.4 L8.7,11.2 M7.3,4.8 L8.5,3.6 A2.6,2.6 0 0 1 12.2,7.3 L11,8.5");
    private static readonly Geometry CheckIcon = Freeze("M8,14 A6,6 0 1 1 8,2 A6,6 0 1 1 8,14 Z M5.5,8.2 L7.2,9.9 L10.8,6.2");
    private static readonly Geometry RotateIcon = Freeze("M4.5,3 L10.5,3 C11.1,3 11.5,3.4 11.5,4 L11.5,12 C11.5,12.6 11.1,13 10.5,13 L4.5,13 C3.9,13 3.5,12.6 3.5,12 L3.5,4 C3.5,3.4 3.9,3 4.5,3 Z");
    private static readonly Geometry SwitchIcon = Freeze("M3,5.5 L12.5,5.5 M10,3 L12.5,5.5 L10,8 M13,10.5 L3.5,10.5 M6,8 L3.5,10.5 L6,13");

    public HelpLinkControl()
    {
        InitializeComponent();
    }

    public void SetContent(HelpPopoverContent content)
    {
        TitleText.Text = content.Title;
        ReasonsList.ItemsSource = content.Reasons
            .Select(r => new ReasonRow(IconFor(r.Icon), r.Title, r.Detail))
            .ToArray();

        if (!string.IsNullOrWhiteSpace(content.Footnote))
        {
            FootnoteText.Text = content.Footnote;
            FootnotePanel.Visibility = Visibility.Visible;
        }
        else
        {
            FootnotePanel.Visibility = Visibility.Collapsed;
        }
    }

    private void OnTogglePopup(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        HelpPopup.IsOpen = !HelpPopup.IsOpen;
    }

    private static Geometry IconFor(HelpReasonIcon icon) => icon switch
    {
        HelpReasonIcon.Power => PowerIcon,
        HelpReasonIcon.Link => LinkIcon,
        HelpReasonIcon.Check => CheckIcon,
        HelpReasonIcon.Rotate => RotateIcon,
        _ => SwitchIcon
    };

    private static Geometry Freeze(string data)
    {
        var g = Geometry.Parse(data);
        g.Freeze();
        return g;
    }
}
