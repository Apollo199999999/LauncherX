using LauncherXWinUI.Classes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using WinUIEx;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace LauncherXWinUI.Controls.GridViewItems
{
    /// <summary>
    /// An empty window that can be used on its own or navigated to within a Frame.
    /// Most of the logic for this window is handled in GridViewTile, as this is merely a dialog for that
    /// </summary>
    public sealed partial class EditItemWindow : WinUIEx.WindowEx
    {
        // Variables to store the original DecodeWidth in the EditDialogImage
        public int OriginalDecodeWidth = 0;

        // The exact BitmapImage instance whose DecodePixelWidth we changed. It is the SHARED
        // cached icon object (IconHelpers.MemoryCache), so the change must be undone on window
        // close (not only from the Close button — Save closes the window directly).
        private BitmapImage _decodedIcon;

        public EditItemWindow()
        {
            this.InitializeComponent();
            this.Closed += (s, e) => RestoreIconDecode();
        }

        private void RestoreIconDecode()
        {
            try
            {
                if (_decodedIcon != null)
                {
                    _decodedIcon.DecodePixelWidth = OriginalDecodeWidth;
                    _decodedIcon = null;
                }
            }
            catch { }
        }

        // Event Handlers
        private void Container_Loaded(object sender, RoutedEventArgs e)
        {
            // Set placeholder titlebar for now, before WASDK 1.6
            this.ExtendsContentIntoTitleBar = true;
            this.SetTitleBar(AppTitleBar);

            // Set Window icon
            UIFunctionsClass.SetWindowLauncherXIcon(this);

            // Set Window Background
            UIFunctionsClass.SetWindowBackground(this, ContainerFallbackBackgroundBrush);

            // Disable maximise
            UIFunctionsClass.PreventWindowMaximise(this);

            // Properly set the decode pixel width and height of the icon rendered.
            // Null-guarded: a linked-folder tile whose folder is missing loads with no image
            // source, and dereferencing it here crashed the Loaded handler.
            BitmapImage ItemIcon = EditDialogImage.Source as BitmapImage;
            if (ItemIcon == null) return;
            _decodedIcon = ItemIcon;
            OriginalDecodeWidth = ItemIcon.DecodePixelWidth;
            if (!double.IsNaN(EditDialogImage.Width) && EditDialogImage.Width > 0)
            {
                ItemIcon.DecodePixelWidth = (int)EditDialogImage.Width * 2;
            }
        }

        private void CloseBtn_Click(object sender, RoutedEventArgs e)
        {
            // Reset DecodePixelWidth and DecodePixelHeight of the BitmapImage in the EditDialogImage control - otherwise things will look weird in the main items grid
            RestoreIconDecode();
            this.Close();
        }
    }
}
