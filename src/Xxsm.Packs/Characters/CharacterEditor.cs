namespace Xxsm.Packs.Characters;

/// <summary>The default <see cref="ICharacterEditor"/>: every Character Manager write to the overlay.</summary>
public sealed partial class CharacterEditor(
    IOverlayStore overlays,
    IModRepository mods,
    IModFileOperations modFiles,
    IAppPaths paths,
    TimeProvider time,
    ILogger logger) : ICharacterEditor
{
    private const string DeletionsDirectoryName = "deleted-characters";
    private readonly ILogger _logger = logger.ForContext<CharacterEditor>();

    /// <inheritdoc />
    public async Task<CharacterEditResult> CreateAsync(
        GameData data, NewCharacter request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(request.DisplayName))
        {
            throw new ModOperationException(
                "A character needs a name. Nothing else is required — everything is derived from it.",
                data.GameId);
        }

        var displayName = request.DisplayName.Trim();

        // Everything that reads the overlay is inside the change: it may run again.
        var created = await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var diagnostics = new List<Diagnostic>();

                var taken = data.Variants
                    .Select(variant => variant.InternalName)
                    .Concat((overlay.Variants ?? new Dictionary<string, OverlayVariant>()).Keys);

                var proposal = CharacterNames.ProposeAmong(
                    string.IsNullOrWhiteSpace(request.InternalName) ? displayName : request.InternalName,
                    taken);

                if (!proposal.IsFree)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Info,
                        CharacterDiagnosticCodes.InternalNameAdjusted,
                        $"'{proposal.Wanted}' is already used by '{proposal.CollidesWith}', so the new " +
                        $"character is stored as '{proposal.Name}'. Its name is still '{displayName}'."));
                }

                var internalName = proposal.Name;

                if (request.BaseCharacterId is { Length: > 0 } baseId && data.Find(baseId) is null)
                {
                    diagnostics.Add(UnknownBase(baseId));
                }

                var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { OverlayFields.DisplayName };
                var entry = new OverlayVariant
                {
                    Origin = VariantOrigin.Custom,
                    DisplayName = displayName,
                    CreatedAt = time.GetUtcNow(),
                };

                entry = Set(entry, fields, OverlayFields.BaseCharacterId, request.BaseCharacterId);
                entry = Set(entry, fields, OverlayFields.ModFilesName, request.ModFilesName);
                entry = Set(entry, fields, OverlayFields.Image, request.Image);
                entry = Set(entry, fields, OverlayFields.Notes, request.Notes);

                if (request.IsDefaultVariant is { } isDefault)
                {
                    entry = entry with { IsDefaultVariant = isDefault };
                    fields.Add(OverlayFields.IsDefaultVariant);
                }

                if (request.Aliases is { Count: > 0 } aliases)
                {
                    entry = entry with { Aliases = [.. aliases] };
                    fields.Add(OverlayFields.Aliases);
                }

                if (request.Attributes is { Count: > 0 } attributes)
                {
                    entry = entry with { Attributes = attributes };
                    fields.Add(OverlayFields.Attributes);
                }

                if (request.Hidden)
                {
                    entry = entry with { Hidden = true };
                    fields.Add(OverlayFields.Hidden);
                }

                entry = entry with { SpecifiedFields = fields };

                var variants = Variants(overlay);
                variants[internalName] = entry;

                var hashes = Normalise(request.Hashes, internalName);
                var updated = overlay with { GameId = data.GameId, Variants = variants };

                if (hashes.Count > 0)
                {
                    diagnostics.AddRange(Inspect(data, internalName, hashes, existing: []));
                    updated = WithAddedHashes(updated, hashes);
                }

                return OverlayUpdate.Write(
                    updated, (Name: internalName, Proposal: proposal, Diagnostics: diagnostics, Hashes: hashes.Count));
            },
            cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Created character {InternalName} ({DisplayName}) for {GameId} with {Hashes} hashes",
            created.Name,
            displayName,
            data.GameId,
            created.Hashes);

        return new CharacterEditResult
        {
            InternalName = created.Name,
            DisplayName = displayName,
            Origin = VariantOrigin.Custom,
            Changed = true,
            RequestedInternalName = created.Proposal.IsFree ? null : created.Proposal.Wanted,
            Diagnostics = created.Diagnostics,
            HashCount = created.Hashes,
        };
    }

    /// <inheritdoc />
    public async Task<CharacterEditResult> EditAsync(
        GameData data,
        string internalName,
        CharacterEdit edit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(edit);

        var variant = Require(data, internalName);

        if (edit.IsEmpty)
        {
            return Unchanged(variant);
        }

        if (edit.DisplayName is { IsSet: true, Value: var newName } && string.IsNullOrWhiteSpace(newName))
        {
            throw new ModOperationException(
                $"'{variant.DisplayName}' cannot be given a blank name. To go back to the pack's " +
                "name, reset the name instead.",
                internalName);
        }

        if (edit.BaseCharacterId is { IsSet: true, Value: { Length: > 0 } ownId }
            && PathComparer.AreNamesEqual(ownId, variant.InternalName))
        {
            throw new ModOperationException(
                $"'{variant.DisplayName}' cannot be an outfit of itself.",
                internalName);
        }

        var diagnostics = new List<Diagnostic>();

        if (edit.BaseCharacterId is { IsSet: true, Value: { Length: > 0 } baseId } && data.Find(baseId) is null)
        {
            diagnostics.Add(UnknownBase(baseId));
        }

        var edited = await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var variants = Variants(overlay);
                var entry = Existing(variants, internalName);
                var fields = Specified(entry);

                entry = Apply(entry, fields, OverlayFields.DisplayName, edit.DisplayName, value => value.Trim());
                entry = Apply(entry, fields, OverlayFields.BaseCharacterId, edit.BaseCharacterId);
                entry = Apply(entry, fields, OverlayFields.ModFilesName, edit.ModFilesName);
                entry = Apply(entry, fields, OverlayFields.Image, edit.Image);
                entry = Apply(entry, fields, OverlayFields.Notes, edit.Notes);

                if (edit.IsDefaultVariant.IsSet)
                {
                    entry = entry with { IsDefaultVariant = edit.IsDefaultVariant.Value };
                    fields.Add(OverlayFields.IsDefaultVariant);
                }

                if (edit.Hidden.IsSet)
                {
                    // Asking for the pack's own hidden value takes the override out rather than locking the character.
                    if (variant.Origin != VariantOrigin.Custom && edit.Hidden.Value == PackHidden(data, internalName))
                    {
                        fields.Remove(OverlayFields.Hidden);
                        entry = entry with { Hidden = null };
                    }
                    else
                    {
                        entry = entry with { Hidden = edit.Hidden.Value };
                        fields.Add(OverlayFields.Hidden);
                    }
                }

                if (edit.Aliases.IsSet)
                {
                    entry = entry with
                    {
                        Aliases = edit.Aliases.Value is { } list
                            ? [.. list.Where(alias => !string.IsNullOrWhiteSpace(alias)).Select(alias => alias.Trim())]
                            : null,
                    };

                    fields.Add(OverlayFields.Aliases);
                }

                if (edit.Attributes.IsSet)
                {
                    entry = entry with { Attributes = edit.Attributes.Value };
                    fields.Add(OverlayFields.Attributes);
                }

                entry = ForgetPins(entry, field => field switch
                {
                    OverlayFields.DisplayName => edit.DisplayName.IsSet,
                    OverlayFields.BaseCharacterId => edit.BaseCharacterId.IsSet,
                    OverlayFields.ModFilesName => edit.ModFilesName.IsSet,
                    OverlayFields.Image => edit.Image.IsSet,
                    OverlayFields.Notes => edit.Notes.IsSet,
                    OverlayFields.IsDefaultVariant => edit.IsDefaultVariant.IsSet,
                    OverlayFields.Hidden => edit.Hidden.IsSet,
                    OverlayFields.Aliases => edit.Aliases.IsSet,
                    OverlayFields.Attributes => edit.Attributes.IsSet,
                    _ => false,
                });

                if (!HasCorrections(overlay, internalName, entry, fields))
                {
                    if (!variants.Remove(internalName))
                    {
                        return OverlayUpdate.Keep((Origin: (VariantOrigin?)null, Fields: fields, Count: variant.Hashes.Count));
                    }

                    var released = ReleaseHashes(overlay with { GameId = data.GameId, Variants = variants }, internalName, entry);
                    return OverlayUpdate.Write(released, (Origin: (VariantOrigin?)VariantOrigin.Pack, Fields: fields,
                        Count: GameDataService.HashCount(data.Pack, internalName, released)));
                }

                // Touching any field of a pack variant makes it modified and locks it, on purpose.
                entry = entry with
                {
                    SpecifiedFields = fields,
                    Origin = entry.Origin ?? VariantOrigin.Modified,
                    Locked = entry.Locked ?? true,
                };

                variants[internalName] = entry;

                return OverlayUpdate.Write(
                    overlay with { GameId = data.GameId, Variants = variants },
                    (Origin: (VariantOrigin?)(entry.Origin ?? VariantOrigin.Modified), Fields: fields, Count: variant.Hashes.Count));
            },
            cancellationToken).ConfigureAwait(false);

        if (edited.Origin is not { } origin)
        {
            return Unchanged(variant);
        }

        if (origin == VariantOrigin.Pack)
        {
            _logger.Information(
                "Edited character {InternalName} for {GameId} back to the pack's own values. Origin is now {Origin}",
                internalName,
                data.GameId,
                VariantOrigin.Pack);

            return new CharacterEditResult
            {
                InternalName = internalName,
                DisplayName = variant.DisplayName,
                Origin = VariantOrigin.Pack,
                Changed = true,
                Diagnostics = diagnostics,
                HashCount = edited.Count,
            };
        }

        _logger.Information(
            "Edited character {InternalName} for {GameId}: {Fields}. Origin is now {Origin}",
            internalName,
            data.GameId,
            string.Join(", ", edited.Fields),
            origin);

        return new CharacterEditResult
        {
            InternalName = internalName,
            DisplayName = edit.DisplayName is { IsSet: true, Value: { Length: > 0 } typed }
                ? typed.Trim()
                : variant.DisplayName,
            Origin = origin,
            Changed = true,
            Diagnostics = diagnostics,
            HashCount = variant.Hashes.Count,
        };
    }

    private static MergedVariant Require(GameData data, string internalName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(internalName);

        return data.Find(internalName)
            ?? throw new ModOperationException(
                $"There is no character called '{internalName}' in {data.GameId}.", internalName);
    }

    private static CharacterEditResult Unchanged(MergedVariant variant) => new()
    {
        InternalName = variant.InternalName,
        DisplayName = variant.DisplayName,
        Origin = variant.Origin,
        Changed = false,
        HashCount = variant.Hashes.Count,
    };

    private static Diagnostic UnknownBase(string baseId) => new(
        DiagnosticSeverity.Warning,
        CharacterDiagnosticCodes.UnknownBaseCharacter,
        $"There is no character called '{baseId}' yet, so this one has no family until there is. " +
        "It still shows in the grid and still takes mods.");

    private static Dictionary<string, OverlayVariant> Variants(PackOverlay overlay) =>
        new(overlay.Variants ?? new Dictionary<string, OverlayVariant>(), StringComparer.OrdinalIgnoreCase);

    private static OverlayVariant Existing(Dictionary<string, OverlayVariant> variants, string internalName) =>
        variants.GetValueOrDefault(internalName) ?? new OverlayVariant();
}
