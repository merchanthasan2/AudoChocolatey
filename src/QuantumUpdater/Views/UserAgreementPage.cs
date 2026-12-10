using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using QuantumUpdater.Services;

namespace QuantumUpdater.Views;

/// <summary>
/// First-run End-User License Agreement &amp; Privacy notice shown before the initial scan.
/// Uses the Full Warm Cream design system consistently.
/// </summary>
public sealed class UserAgreementPage : UserControl
{
    private readonly CheckBox _agreeCheck;
    private readonly Button _continueButton;

    public event Action? Accepted;
    public event Action? Declined;

    public UserAgreementPage()
    {
        Background = Theme.Canvas;

        var panel = new StackPanel
        {
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 16, 0, 32),
            Spacing = 14,
        };

        var headerRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
        };
        headerRow.Children.Add(BrandAssets.Emblem(40));
        var headingStack = new StackPanel { Spacing = 2 };
        headingStack.Children.Add(Chrome.WrapWithAccentBar(Chrome.Title("DeskVerve Software Agreement")));
        headingStack.Children.Add(Chrome.Caption($"Agreement version {UserAgreementStore.CurrentVersion} · Quantum Step · Please review before continuing"));
        headerRow.Children.Add(headingStack);
        panel.Children.Add(headerRow);

        var termsStack = new StackPanel { Spacing = 12 };

        AddClause(termsStack,
            "1. License & Responsibility (MIT Open Source)",
            "DeskVerve is published by Quantum Step under the MIT License and provided \"as is\", without warranty of any kind. Before confirming software removals, major upgrades, or cleanup actions, you remain responsible for ensuring important personal files are backed up.");

        AddClause(termsStack,
            "2. Local System & Administrator Operations",
            "DeskVerve manages application installs, updates, and uninstalls directly on your PC using Windows Package Manager (WinGet), Microsoft Store packages, Scoop, Chocolatey, verified GitHub Releases, Windows Task Scheduler, and Windows Disk Cleanup APIs. Actions run locally under your approval.");

        AddClause(termsStack,
            "3. Automatic Startup & Update Checks (On by Default)",
            "By default, DeskVerve registers a logon task so it starts automatically with Windows (when installed under Program Files) and checks daily for app updates. You can turn Start with Windows or automatic update checks off at any time in Settings & About.");

        AddClause(termsStack,
            "4. Privacy & Outbound Connections",
            "Your installed software inventory, icon cache, and settings stay locally under %LOCALAPPDATA%\\QuantumUpdater. DeskVerve collects no advertising telemetry. Outbound HTTPS connections go strictly to official software catalogs (Microsoft/WinGet, Scoop, Chocolatey), official GitHub release endpoints, or Quantum Step only if you optionally sign in.");

        panel.Children.Add(Chrome.Card(termsStack));

        _agreeCheck = new CheckBox
        {
            Content = "I have read and agree to the DeskVerve User Agreement and Privacy Notice.",
            Foreground = Theme.Text,
            FontFamily = Chrome.Font,
            FontSize = Theme.BodySize,
            IsChecked = false,
        };

        _continueButton = Chrome.Action("Agree & Continue");
        _continueButton.IsEnabled = false;
        _agreeCheck.Checked += (_, _) => _continueButton.IsEnabled = true;
        _agreeCheck.Unchecked += (_, _) => _continueButton.IsEnabled = false;
        _continueButton.Click += (_, _) => Accepted?.Invoke();

        var declineButton = Chrome.SecondaryButton("Decline & Exit");
        declineButton.Click += (_, _) => Declined?.Invoke();

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
        };
        actions.Children.Add(_continueButton);
        actions.Children.Add(declineButton);

        var footerStack = new StackPanel { Spacing = 12 };
        footerStack.Children.Add(_agreeCheck);
        footerStack.Children.Add(actions);
        panel.Children.Add(Chrome.Card(footerStack));

        Content = new ScrollViewer
        {
            Background = Theme.Canvas,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = panel,
        };
    }

    private static void AddClause(StackPanel parent, string heading, string body)
    {
        var item = new StackPanel { Spacing = 3 };
        item.Children.Add(new TextBlock
        {
            Text = heading,
            FontFamily = Chrome.Font,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = Theme.Text,
        });
        item.Children.Add(Chrome.Line(body, Theme.Muted));
        parent.Children.Add(item);
    }
}
