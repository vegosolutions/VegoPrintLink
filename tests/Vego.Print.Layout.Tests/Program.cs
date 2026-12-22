using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var xml = XDocument.Load("src/Vego.Print.Desktop/MainWindow.xaml");
        foreach (var attr in xml.Descendants().Attributes()
            .Where(a => a.Name.LocalName is "Class" or "Click" or "Icon" or "Source").ToList()) attr.Remove();
        foreach (var (width, height) in new[] { (420d, 320d), (670d, 500d), (880d, 760d) })
        {
            var window = (Window)XamlReader.Parse(xml.ToString());
            var viewport = (ScrollViewer)window.Content;
            viewport.Measure(new Size(width, height));
            viewport.Arrange(new Rect(0, 0, width, height));
            viewport.UpdateLayout();
            var printers = (ListBox)window.FindName("RemotePrinters");
            var activity = (ListBox)window.FindName("Activity");
            if (printers.ActualHeight < 129 || activity.ActualHeight < 149 || viewport.ScrollableHeight <= 0)
                throw new Exception($"Conteúdo cortado em {width} × {height}: lista {printers.ActualHeight}, atividade {activity.ActualHeight}, rolagem {viewport.ScrollableHeight}");
            Console.WriteLine($"OK: {width} × {height}, lista {printers.ActualHeight}, rolagem {viewport.ScrollableHeight}");
        }
    }
}
