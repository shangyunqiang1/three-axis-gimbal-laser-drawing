using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LaserDrawing.App;

public partial class EngineerWorkspace : UserControl
{
    public EngineerWorkspace() => InitializeComponent();

    private void EngineerTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender)) return;
        WorkspaceScrollViewer.ScrollToTop();
        Dispatcher.BeginInvoke(() => WorkspaceScrollViewer.ScrollToTop(), DispatcherPriority.Loaded);
    }

    private void EngineerTabs_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        if (e.OriginalSource is TabItem) e.Handled = true;
    }
}
