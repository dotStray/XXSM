namespace Xxsm.Desktop.ViewModels;

public abstract class ObservableState : ObservableObject
{
    /// <summary>Raises each named property's notification synchronously, in the supplied order.</summary>
    protected void OnPropertiesChanged(params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties)
        {
            OnPropertyChanged(property);
        }
    }
}
