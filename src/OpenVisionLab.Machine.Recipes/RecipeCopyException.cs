namespace OpenVisionLab.Machine.Recipes;

public enum RecipeCopyError
{
    InvalidAssetReference,
    ImageSetAssets,
    DestinationConflict,
    ProtectedExample,
    InvalidPackage,
    ImportPackage,
    PackageExists,
    ExportPackage,
    UnsupportedPackageFile,
    PackageFileCountExceeded,
    PackageDocumentTooLarge,
    PackageContentTooLarge,
    PackageManifestTooLarge
}

/// <summary>Stable error category and the file or image set needed to localize a copy failure.</summary>
public sealed class RecipeCopyException : IOException
{
    internal RecipeCopyException(RecipeCopyError error, string? subject = null, Exception? inner = null)
        : base(error switch
        {
            RecipeCopyError.InvalidAssetReference => "The recipe has an invalid asset reference.",
            RecipeCopyError.ImageSetAssets => $"Could not copy the assets of image set '{subject}'.",
            RecipeCopyError.DestinationConflict => $"An existing asset differs at '{subject}'.",
            RecipeCopyError.ProtectedExample => "The destination would overwrite a protected example.",
            RecipeCopyError.InvalidPackage => "The recipe package or its contents could not be verified.",
            RecipeCopyError.ImportPackage => "The recipe package could not be unpacked.",
            RecipeCopyError.PackageExists => "The recipe package destination already exists.",
            RecipeCopyError.ExportPackage => "The recipe package could not be saved.",
            RecipeCopyError.UnsupportedPackageFile => $"The package does not support the file type of '{subject}'.",
            RecipeCopyError.PackageFileCountExceeded => "The package has too many files.",
            RecipeCopyError.PackageDocumentTooLarge => "The recipe and its history exceed the document size limit.",
            RecipeCopyError.PackageContentTooLarge => "The uncompressed package contents exceed the size limit.",
            RecipeCopyError.PackageManifestTooLarge => "The package file list exceeds the size limit.",
            _ => "The recipe could not be copied."
        }, inner)
    {
        Error = error;
        Subject = subject;
    }

    public RecipeCopyError Error { get; }
    public string? Subject { get; }
}
