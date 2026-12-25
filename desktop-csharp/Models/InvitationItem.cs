using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using LinkedInManager.Services;

namespace LinkedInManager.Models;

public enum InvitationStatus
{
    Pending = 0,
    Withdrawn = 1,
    Closed = 2 // no longer listed on LinkedIn's Sent page (accepted, declined or expired)
}

public class InvitationItem : INotifyPropertyChanged
{
    private InvitationStatus _status;
    private bool _isSelected;
    private ImageSource? _avatarImage;

    public string Key { get; set; } = "";
    public string Direction { get; set; } = ""; // "OUTGOING" or "INCOMING"
    public string PersonName { get; set; } = "";
    public string ProfileUrl { get; set; } = "";
    public string SentAtRaw { get; set; } = "";
    public long SentTicks { get; set; }
    public string Message { get; set; } = "";
    public bool IsConnected { get; set; }

    public bool IsOutgoing => Direction.Equals("OUTGOING", StringComparison.OrdinalIgnoreCase);

    public string DirectionLabel => IsOutgoing
        ? Loc.S("Gönderilen", "Sent")
        : Loc.S("Alınan", "Received");

    public InvitationStatus Status
    {
        get => _status;
        set
        {
            if (_status != value)
            {
                _status = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(StatusLabel));
            }
        }
    }

    public string StatusLabel => Status switch
    {
        InvitationStatus.Withdrawn => Loc.S("İptal Edildi", "Withdrawn"),
        InvitationStatus.Closed => IsConnected ? Loc.S("Bağlantı Oldu", "Connected") : Loc.S("Artık Beklemiyor", "No Longer Pending"),
        _ => IsConnected ? Loc.S("Bağlantı Oldu", "Connected") : Loc.S("Bekliyor", "Pending")
    };

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    public ImageSource? AvatarImage
    {
        get => _avatarImage;
        set
        {
            if (!ReferenceEquals(_avatarImage, value))
            {
                _avatarImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasAvatar));
            }
        }
    }

    public bool HasAvatar => _avatarImage != null;

    public string Initials
    {
        get
        {
            var parts = PersonName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "?";
            if (parts.Length == 1) return parts[0][..1].ToUpperInvariant();
            return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[^1][0])}";
        }
    }

    public void RefreshLocalizedLabels()
    {
        OnPropertyChanged(nameof(DirectionLabel));
        OnPropertyChanged(nameof(StatusLabel));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
