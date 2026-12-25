using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using LinkedInManager.Services;

namespace LinkedInManager.Models;

public enum ConnectionStatus
{
    Unmarked = 0,
    Keep = 1,
    Review = 2,
    Remove = 3,
    Removed = 4
}

public class ConnectionItem : INotifyPropertyChanged
{
    private int _index;
    private string _firstName = "";
    private string _lastName = "";
    private string _url = "";
    private DateTime? _connectedDate;
    private ConnectionStatus _status;
    private string _group = "";
    private string _note = "";
    private string _location = "";
    private string _headline = "";
    private string _removedAt = "";
    private ImageSource? _avatarImage;
    private int _messageCount;
    private int _endorsementCount;
    private string _invitationDirection = "";
    private bool _isSelected;

    // Cached computed strings to avoid repeated allocations during filtering/scrolling
    private string? _fullName;
    private string? _initials;
    private string? _key;
    private string? _connectedYear;
    private string? _interactionSummary;

    public int Index
    {
        get => _index;
        set
        {
            if (_index != value)
            {
                _index = value;
                _key = null;
            }
        }
    }

    public string FirstName
    {
        get => _firstName;
        set
        {
            if (_firstName != value)
            {
                _firstName = value;
                _fullName = null;
                _initials = null;
                _key = null;
            }
        }
    }

    public string LastName
    {
        get => _lastName;
        set
        {
            if (_lastName != value)
            {
                _lastName = value;
                _fullName = null;
                _initials = null;
                _key = null;
            }
        }
    }

    public string FullName => _fullName ??= ComputeFullName();

    public string Url
    {
        get => _url;
        set
        {
            if (_url != value)
            {
                _url = value;
                _key = null;
            }
        }
    }

    public string Company { get; set; } = "";
    public string Position { get; set; } = "";
    public string ConnectedOnRaw { get; set; } = "";

    public DateTime? ConnectedDate
    {
        get => _connectedDate;
        set
        {
            if (_connectedDate != value)
            {
                _connectedDate = value;
                _connectedYear = null;
            }
        }
    }

    public string ConnectedYear => _connectedYear ??= (_connectedDate?.Year.ToString(CultureInfo.InvariantCulture) ?? "");

    public string Initials => _initials ??= ComputeInitials();

    public string Key => _key ??= ComputeKey();

    public ConnectionStatus Status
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
        ConnectionStatus.Keep => Loc.S("Kalsın", "Keep"),
        ConnectionStatus.Review => Loc.S("İncele", "Review"),
        ConnectionStatus.Remove => Loc.S("Silinecek", "To Remove"),
        ConnectionStatus.Removed => Loc.S("Kaldırıldı", "Removed"),
        _ => Loc.S("İşaretsiz", "Unmarked")
    };

    public string Group
    {
        get => _group;
        set { if (_group != value) { _group = value; OnPropertyChanged(); } }
    }

    public string Note
    {
        get => _note;
        set { if (_note != value) { _note = value; OnPropertyChanged(); } }
    }

    public string Location
    {
        get => _location;
        set { if (_location != value) { _location = value; OnPropertyChanged(); } }
    }

    public string Headline
    {
        get => _headline;
        set { if (_headline != value) { _headline = value; OnPropertyChanged(); } }
    }

    public string RemovedAt
    {
        get => _removedAt;
        set { if (_removedAt != value) { _removedAt = value; OnPropertyChanged(); } }
    }

    public ImageSource? AvatarImage
    {
        get => _avatarImage;
        set
        {
            if (_avatarImage != value)
            {
                _avatarImage = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasAvatar));
            }
        }
    }

    public int MessageCount
    {
        get => _messageCount;
        set
        {
            if (_messageCount != value)
            {
                _messageCount = value;
                _interactionSummary = null;
            }
        }
    }

    public string LastMessageDate { get; set; } = "";

    public int EndorsementCount
    {
        get => _endorsementCount;
        set
        {
            if (_endorsementCount != value)
            {
                _endorsementCount = value;
                _interactionSummary = null;
            }
        }
    }

    public string InvitationDirection
    {
        get => _invitationDirection;
        set
        {
            if (_invitationDirection != value)
            {
                _invitationDirection = value;
                _interactionSummary = null;
            }
        }
    }

    public int InteractionScore =>
        (_messageCount * 10) +
        (_endorsementCount * 5) +
        (_invitationDirection == "Ben Ekledim" ? 2 : _invitationDirection == "Beni Ekledi" ? 1 : 0);

    public string InteractionSummary => _interactionSummary ??= ComputeInteractionSummary();

    public bool HasInteraction => _messageCount > 0 || _endorsementCount > 0;

    public bool HasAvatar => _avatarImage != null;

    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; OnPropertyChanged(); } }
    }

    private string ComputeFullName()
    {
        if (string.IsNullOrEmpty(_lastName)) return _firstName.Trim();
        if (string.IsNullOrEmpty(_firstName)) return _lastName.Trim();
        return $"{_firstName} {_lastName}".Trim();
    }

    private string ComputeInitials()
    {
        char a = _firstName.Length > 0 ? char.ToUpperInvariant(_firstName[0]) : '\0';
        char b = _lastName.Length > 0 ? char.ToUpperInvariant(_lastName[0]) : '\0';
        if (a != '\0' && b != '\0') return new string([a, b]);
        if (a != '\0') return a.ToString();
        if (b != '\0') return b.ToString();
        return "?";
    }

    private string ComputeKey() =>
        !string.IsNullOrWhiteSpace(_url)
            ? _url.Trim().ToLowerInvariant()
            : $"row_{_index}_{_firstName}_{_lastName}";

    public void RefreshLocalizedLabels()
    {
        _interactionSummary = null;
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(InteractionSummary));
    }

    private string ComputeInteractionSummary()
    {
        string inv = _invitationDirection switch
        {
            "Ben Ekledim" => Loc.S("Ben Ekledim", "Sent by Me"),
            "Beni Ekledi" => Loc.S("Beni Ekledi", "Incoming"),
            _ => _invitationDirection
        };

        if (_messageCount == 0 && _endorsementCount == 0)
            return string.IsNullOrEmpty(inv) ? "—" : inv;

        var parts = new List<string>(3);
        if (_messageCount > 0) parts.Add(Loc.F("{0} msj", "{0} msg", _messageCount));
        if (_endorsementCount > 0) parts.Add(Loc.F("{0} onay", "{0} end.", _endorsementCount));
        if (!string.IsNullOrEmpty(inv)) parts.Add(inv);
        return string.Join(" · ", parts);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
