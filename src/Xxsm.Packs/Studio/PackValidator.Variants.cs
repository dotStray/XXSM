namespace Xxsm.Packs.Studio;

public static partial class PackValidator
{

    private static void ValidateVariants(
        PackDraft draft,
        Dictionary<string, PackVariant> kept,
        Func<string, long?>? imageBytes,
        List<PackDiagnostic> problems)
    {
        var game = draft.Game;
        var attributes = game.Attributes ?? new Dictionary<string, AttributeDefinition>();

        var byFolder = new Dictionary<string, List<PackVariant>>(StringComparer.OrdinalIgnoreCase);
        var byMatchKey = new Dictionary<string, List<PackVariant>>(StringComparer.Ordinal);

        foreach (var variant in kept.Values)
        {
            var id = variant.InternalName;

            if (string.IsNullOrWhiteSpace(variant.DisplayName))
            {
                problems.Add(Warning(
                    PackValidationCodes.VariantWithoutDisplayName,
                    $"'{id}' has no display name, so its internal name is shown instead.",
                    PackSchema.VariantsFile,
                    id,
                    On(PackDiagnosticFields.DisplayName, id)));
            }

            var folder = string.IsNullOrWhiteSpace(variant.ModFilesName) ? id : variant.ModFilesName;

            if (ModsFolderLayout.DescribeUnusableFolderName(folder) is { } why)
            {
                problems.Add(Error(
                    PackValidationCodes.FolderNameUnusable,
                    $"{Name(variant)} would have its mods filed in a folder called '{PathDisplay.Show(folder)}', which cannot work. {why}",
                    PackSchema.VariantsFile,
                    id,
                    On(PackDiagnosticFields.ModFilesName, id)));
            }
            else
            {
                Group(byFolder, folder, variant);

                if (string.Equals(folder, ModsFolderLayout.UnsortedFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add(Warning(
                        PackValidationCodes.FolderIsOthers,
                        $"{Name(variant)} would have its mods filed in '{PathDisplay.Show(folder)}', the folder mods nobody can " +
                        "identify go to. They would be mixed up with those.",
                        PackSchema.VariantsFile,
                        id,
                        On(PackDiagnosticFields.ModFilesName, id)));
                }
            }

            var matchKey = SortName.Normalize(id);
            if (matchKey.Length > 0)
            {
                Group(byMatchKey, matchKey, variant);
            }

            ValidateAttributeValues(variant, attributes, problems);
            ValidatePortrait(variant, imageBytes, problems);
        }

        foreach (var (folder, sharing) in byFolder)
        {
            if (sharing.Count > 1)
            {
                problems.Add(Error(
                    PackValidationCodes.FolderNameShared,
                    $"{Names(sharing)} would all file their mods in the same folder, '{PathDisplay.Show(folder)}'. " +
                    "Give each its own mod folder name.",
                    PackSchema.VariantsFile,
                    sharing[0].InternalName,
                    On(PackDiagnosticFields.ModFilesName, sharing.Select(v => v.InternalName))));
            }
        }

        foreach (var (_, alike) in byMatchKey)
        {
            if (alike.Count > 1)
            {
                problems.Add(Warning(
                    PackValidationCodes.NamesIndistinct,
                    $"{Names(alike)} look the same when a mod is matched by name, so a mod found only by its " +
                    "name could be filed under either.",
                    PackSchema.VariantsFile,
                    alike[0].InternalName,
                    On(PackDiagnosticFields.DisplayName, alike.Select(v => v.InternalName))));
            }
        }
    }

    private static void ValidateAttributeValues(
        PackVariant variant,
        IReadOnlyDictionary<string, AttributeDefinition> attributes,
        List<PackDiagnostic> problems)
    {
        foreach (var (key, value) in variant.Attributes ?? new Dictionary<string, AttributeValue>())
        {
            var declared = attributes.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));

            if (declared.Value is null)
            {
                problems.Add(Warning(
                    PackValidationCodes.AttributeUndeclared,
                    $"{Name(variant)} sets '{key}', which is not one of the game's attributes, so no filter will use it.",
                    PackSchema.VariantsFile,
                    variant.InternalName,
                    new PackDiagnosticTarget
                    {
                        Field = PackDiagnosticFields.AttributeDefinition,
                        Attribute = key,
                        Characters = [variant.InternalName],
                    }));
                continue;
            }

            var label = Label(declared.Value.DisplayName, declared.Key);

            if (declared.Value.IsNumeric)
            {
                if (value.Number is null)
                {
                    problems.Add(Warning(
                        PackValidationCodes.AttributeNotNumber,
                        $"{Name(variant)} has {label} set to '{value}', but {label} is a number.",
                        PackSchema.VariantsFile,
                        variant.InternalName,
                        new PackDiagnosticTarget
                        {
                            Field = PackDiagnosticFields.AttributeValue,
                            Attribute = declared.Key,
                            Value = value.ToString(),
                            Characters = [variant.InternalName],
                        }));
                }

                continue;
            }

            var allowed = (declared.Value.Values ?? []).Select(v => v.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var id in value.Ids.Where(id => !allowed.Contains(id)))
            {
                problems.Add(Warning(
                    PackValidationCodes.AttributeValueUndeclared,
                    $"{Name(variant)} has {label} set to '{id}', which is not one of the values {label} lists.",
                    PackSchema.VariantsFile,
                    variant.InternalName,
                    new PackDiagnosticTarget
                    {
                        Field = PackDiagnosticFields.AttributeValue,
                        Attribute = declared.Key,
                        Value = id,
                        Characters = [variant.InternalName],
                    }));
            }
        }
    }

    private static void ValidatePortrait(
        PackVariant variant,
        Func<string, long?>? imageBytes,
        List<PackDiagnostic> problems)
    {
        var image = variant.Image;

        if (string.IsNullOrWhiteSpace(image))
        {
            problems.Add(Warning(
                PackValidationCodes.PortraitMissing,
                $"{Name(variant)} has no portrait, so its tile shows initials.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
            return;
        }

        // The one rule the application opens pictures by, so Studio never passes what the grid would not show.
        if (UntrustedLocation.IsWebAddress(image, out _))
        {
            // A web address: the application fetches and caches it.
            return;
        }

        if (Uri.TryCreate(image, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp)
        {
            problems.Add(Error(
                PackValidationCodes.PortraitOutsidePack,
                $"{Name(variant)}'s portrait is on a plain http address ('{image}'), which XXSM does not fetch: " +
                "anyone on the way could change it. Use the https address.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
            return;
        }

        if (image.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(image))
        {
            problems.Add(Error(
                PackValidationCodes.PortraitOutsidePack,
                $"{Name(variant)}'s portrait is a file on this computer ('{image}'), which nobody else has. " +
                "Add the picture to the pack instead.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
            return;
        }

        if (!UntrustedLocation.TryResolveInside(PortableRoot, image, out _))
        {
            problems.Add(Error(
                PackValidationCodes.PortraitOutsidePack,
                $"{Name(variant)}'s portrait ('{image}') is neither a file in the pack nor an https address, " +
                "so XXSM would not open it. Put the picture in the pack's images folder.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
            return;
        }

        if (imageBytes is null)
        {
            return;
        }

        var size = imageBytes(image);

        if (size is null)
        {
            problems.Add(Warning(
                PackValidationCodes.PortraitFileMissing,
                $"{Name(variant)}'s portrait is '{image}', but there is no such picture in the pack, so its tile " +
                "shows initials.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
        }
        else if (size > LargePictureBytes)
        {
            problems.Add(Warning(
                PackValidationCodes.PortraitTooLarge,
                $"{Name(variant)}'s portrait is {Kilobytes(size.Value)} KB. Everyone who installs the pack downloads " +
                $"it, so a picture about 512 pixels across and under {Kilobytes(LargePictureBytes)} KB is plenty.",
                PackSchema.VariantsFile,
                variant.InternalName,
                On(PackDiagnosticFields.Image, variant.InternalName)));
        }
    }

    private static void ValidateFamilies(Dictionary<string, PackVariant> kept, List<PackDiagnostic> problems)
    {
        var families = new Dictionary<string, List<PackVariant>>(StringComparer.OrdinalIgnoreCase);

        foreach (var variant in kept.Values)
        {
            var family = variant.InternalName;

            if (variant.BaseCharacterId is { Length: > 0 } parentId)
            {
                if (string.Equals(parentId, variant.InternalName, StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add(Error(
                        PackDiagnosticCodes.SelfReferencingFamily,
                        $"{Name(variant)} is listed as an outfit of itself.",
                        PackSchema.VariantsFile,
                        variant.InternalName,
                        On(PackDiagnosticFields.BaseCharacterId, variant.InternalName)));
                }
                else if (!kept.TryGetValue(parentId, out var parent))
                {
                    problems.Add(Error(
                        PackDiagnosticCodes.DanglingBaseCharacter,
                        $"{Name(variant)} is an outfit of '{parentId}', but there is no character with that internal name.",
                        PackSchema.VariantsFile,
                        variant.InternalName,
                        On(PackDiagnosticFields.BaseCharacterId, variant.InternalName)));
                }
                else
                {
                    family = parent.InternalName;

                    if (parent.BaseCharacterId is { Length: > 0 } grandparent
                        && !string.Equals(grandparent, parent.InternalName, StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add(Error(
                            PackValidationCodes.OutfitOfOutfit,
                            $"{Name(variant)} is an outfit of {Name(parent)}, which is itself an outfit of " +
                            $"'{grandparent}'. Make it an outfit of '{grandparent}' instead.",
                            PackSchema.VariantsFile,
                            variant.InternalName,
                            On(PackDiagnosticFields.BaseCharacterId, variant.InternalName, parent.InternalName)));
                    }
                }
            }

            Group(families, family, variant);
        }

        foreach (var (familyId, members) in families)
        {
            // As the merge does: a base with no flag is its family's default, a skin with none is not.
            var defaults = members
                .Where(m => m.IsDefaultVariant ?? string.Equals(m.InternalName, familyId, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var head = kept[familyId];

            if (defaults.Count == 0)
            {
                problems.Add(Warning(
                    PackDiagnosticCodes.FamilyWithoutDefault,
                    $"None of the outfits in {Name(head)}'s family is marked as the default, so {Name(head)} " +
                    "itself will be used when a mod cannot be told apart.",
                    PackSchema.VariantsFile,
                    head.InternalName,
                    On(PackDiagnosticFields.DefaultOutfit, FamilyOrder(head, members))));
            }
            else if (defaults.Count > 1)
            {
                problems.Add(Error(
                    PackDiagnosticCodes.FamilyWithMultipleDefaults,
                    $"{Names(defaults)} are all marked as the default outfit of {Name(head)}'s family. " +
                    "Only one can be.",
                    PackSchema.VariantsFile,
                    head.InternalName,
                    On(PackDiagnosticFields.DefaultOutfit, FamilyOrder(head, members))));
            }
        }
    }

    /// <summary>A family's members, its head first.</summary>
    private static IEnumerable<string> FamilyOrder(PackVariant head, List<PackVariant> members) =>
        members
            .OrderBy(m => ReferenceEquals(m, head) ? 0 : 1)
            .ThenBy(m => m.InternalName, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.InternalName);
}
