namespace Xxsm.Desktop.ViewModels;

/// <summary>Builds the folder lookup shared by character lists and detail views.</summary>
internal static class InventoryFolders
{
    /// <summary>Indexes folders without case sensitivity, keeping the last folder when names differ only by case.</summary>
    public static Dictionary<string, VariantFolder> ByName(ModsInventory? inventory)
    {
        var folders = new Dictionary<string, VariantFolder>(StringComparer.OrdinalIgnoreCase);

        if (inventory is null)
        {
            return folders;
        }

        foreach (var folder in inventory.VariantFolders)
        {
            folders[folder.Name] = folder;
        }

        return folders;
    }
}
