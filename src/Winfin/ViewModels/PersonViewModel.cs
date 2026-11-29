using Microsoft.UI.Xaml.Media;
using Winfin.Jellyfin;

namespace Winfin.ViewModels;

public sealed class PersonViewModel(BaseItemPerson person)
{
    public BaseItemPerson Person { get; } = person;
    public string Name => Person.Name ?? "";
    public string Role => !string.IsNullOrEmpty(Person.Role) ? Person.Role! : Person.Type ?? "";
    private ImageSource? _image;
    public ImageSource? Image => _image ??= ItemViewModel.Load(App.Client.PersonImage(Person, 200), 96);
}
