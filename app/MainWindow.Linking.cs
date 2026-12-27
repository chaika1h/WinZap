using Microsoft.UI.Xaml;

namespace WinZap;

/// <summary>Linking to the phone: from the first code, or from the moment we
/// are logged out, until the chats show (<see cref="LinkCard"/>).</summary>
public sealed partial class MainWindow
{
    private LinkCard? _link;
    /// <summary>Not linked to a phone, as far as is known.</summary>
    private bool _linking;
    /// <summary>The phone said yes; the connection starts anew with it.</summary>
    private bool _linkMade;
    private DateTime _linkedAt;
    /// <summary>For how long the card says so, to be read.</summary>
    private const int LinkedMs = 1300;

    /// <summary>What is left of that.</summary>
    private int LinkedLeftMs => Math.Clamp(LinkedMs - (int)(DateTime.UtcNow - _linkedAt).TotalMilliseconds, 0, LinkedMs);

    private LinkCard Link()
    {
        if (_link is null)
        {
            _link = new LinkCard();
            _link.NumberGiven += Engine.LinkByPhone;
            _link.ScanWanted += Engine.LinkByCode;
            _link.RetryWanted += Engine.LinkAgain;
            _link.LogOutWanted += () => Logout_Click(this, new RoutedEventArgs());
            PairingView.Children.Add(_link.View);
        }
        return _link;
    }

    /// <summary>No phone is linked (any more): a code is on its way.</summary>
    private void StartLinking()
    {
        (_linking, _linkMade) = (true, false);
        Link().Wait();
        Show(PairingView);
    }

    private void CodeToScan(int size, string modules)
    {
        (_linking, _linkMade) = (true, false);
        Link().ShowCode(size, modules);
        Show(PairingView);
        // Once it is linked, the chats are waited for.
        _justPaired = true;
        _warmedUp = false;
    }

    /// <summary>The connection goes or comes again while there is no link:
    /// the code there was is no good any more.</summary>
    private void LinkingStarts()
    {
        if (!_linking || _linkMade || _link is not { Linking: true })
        {
            return;
        }
        if (!_link.ByNumber)
        {
            _link.Wait();
        }
        else if (_link.TypedAsked)
        {
            _link.NumberFailed("offline");
        }
    }

    private void LinkMade()
    {
        _linkMade = true;
        _linkedAt = DateTime.UtcNow;
        _justPaired = true;
        _warmedUp = false;
        Link().Linked();
        Show(PairingView);
    }

    /// <summary>The network is back while no code could be had.</summary>
    private void LinkOnceBack()
    {
        if (_linking && !_linkMade && _link is { WithoutCode: true })
        {
            _link.Wait();
            Engine.LinkAgain();
        }
    }

    /// <summary>The chats have come: the card lets go of what it holds.</summary>
    private void EndLinking()
    {
        (_linking, _linkMade) = (false, false);
        _link?.Rest();
    }
}
