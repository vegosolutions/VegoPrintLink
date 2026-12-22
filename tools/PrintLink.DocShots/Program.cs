using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

// Render documentation views from the real UI with entirely fictional data.
internal static class Program
{
    [STAThread]
    private static void Main()
    {
        string root = Directory.GetCurrentDirectory();
        string output = Path.Combine(root, "docs", "images");
        Directory.CreateDirectory(output);
        var xml = XDocument.Load(Path.Combine(root, "src", "Vego.Print.Desktop", "MainWindow.xaml"));
        foreach (var attr in xml.Descendants().Attributes()
            .Where(a => a.Name.LocalName is "Class" or "Click" or "Icon").ToList()) attr.Remove();
        foreach (var attr in xml.Descendants().Attributes().Where(a => a.Name.LocalName == "Source"))
            attr.Value = new Uri(Path.Combine(root, "src", "Vego.Print.Desktop", "Assets", "PrintLink.png")).AbsoluteUri;

        foreach (bool host in new[] { true, false })
        {
            var window = (Window)XamlReader.Parse(xml.ToString());
            T Control<T>(string name) where T : FrameworkElement => (T)window.FindName(name);
            Control<TextBox>("KeyBox").Text = "CHAVE-DE-EXEMPLO";
            Control<TextBlock>("NetworkStatus").Text = "Rede ativa";
            Control<Button>("StartButton").IsEnabled = false;
            Control<Button>("StopButton").IsEnabled = true;
            Control<TextBlock>("LocalAddresses").Text = host ? "IPs deste PC · 192.0.2.10" : "IPs deste PC · 192.0.2.20";
            Control<TextBlock>("ShareStatus").Text = host ? "Impressora USB de exemplo" : "Nenhuma compartilhada";
            var local = Control<ComboBox>("LocalPrinters");
            if (host) { local.Items.Add("Impressora USB de exemplo"); local.SelectedIndex = 0; }
            Control<Button>("ShareButton").Content = host ? "Parar compartilhamento" : "Compartilhar";
            Control<Button>("ShareButton").IsEnabled = host;
            var remote = Control<ListBox>("RemotePrinters");
            if (!host)
            {
                remote.Items.Add(new { Display = "Impressora USB de exemplo · HOST-EXEMPLO (192.0.2.10)" });
                remote.SelectedIndex = 0;
                Control<Button>("InstallButton").IsEnabled = true;
                Control<Button>("TestButton").IsEnabled = true;
                Control<TextBlock>("DriverStatus").Text = "Driver no host: Driver de exemplo";
            }
            Control<ListBox>("Activity").Items.Add(host ? "Compartilhando impressora de exemplo" : "Impressora de exemplo encontrada");
            var content = (ScrollViewer)window.Content;
            content.Background = new SolidColorBrush(Color.FromRgb(243, 245, 248));
            const int width = 900, height = 960;
            content.Width = width; content.Height = height;
            content.Measure(new Size(width, height));
            content.Arrange(new Rect(0, 0, width, height));
            content.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(output, host ? "host-exemplo.png" : "cliente-exemplo.png"));
            encoder.Save(file);
            window.Close();
        }
    }
}
