using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Media.Imaging;
using M365PhotoEdit.Core;

namespace M365PhotoEdit.App;

public sealed class BulkPhotoRow(string filePath) : INotifyPropertyChanged
{
    private string status = "Not checked";
    private string target = "";
    public string FilePath { get; } = filePath;
    public string FileName => Path.GetFileName(FilePath);
    public string Target { get => target; set { target = value; Changed(); } }
    public string Status { get => status; set { status = value; Changed(); } }
    public DirectoryUser? User { get; set; }
    public byte[]? Jpeg { get; set; }
    public BitmapSource? Preview { get; set; }
    public bool IsReady => User is not null && Jpeg is not null && Status == "Ready";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
