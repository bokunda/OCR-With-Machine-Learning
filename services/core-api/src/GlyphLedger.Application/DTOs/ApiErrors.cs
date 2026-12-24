namespace GlyphLedger.Application.DTOs;

/// <summary>What a request failed with. The web app translates by code; the message is for everyone else.</summary>
public sealed record ApiError(string Code, string Message, IReadOnlyDictionary<string, object>? Args = null);

/// <summary>Every error the API explains. A web test checks that each code has a Serbian text in web/src/i18n/sr.ts.</summary>
public static class ApiErrors
{
    public static readonly ApiError TooManyRequests =
        new("too_many_requests", "Too many requests. Wait a little and try again.");

    // Account
    public static readonly ApiError UsernameLength =
        new("username_length", "Username must be between 3 and 40 characters.");
    public static readonly ApiError UsernameAt = new("username_at", "Username cannot contain '@'.");
    public static readonly ApiError NameTooLong =
        new("name_too_long", "First and last name must be at most 100 characters.");
    public static readonly ApiError EmailInvalid = new("email_invalid", "A valid email address is required.");
    public static readonly ApiError AccountExists = new("account_exists", "Username or email already exists.");
    public static readonly ApiError InvalidCredentials = new("invalid_credentials", "Invalid credentials.");
    public static readonly ApiError InvalidRefreshToken =
        new("invalid_refresh_token", "Invalid or expired refresh token.");
    public static readonly ApiError WrongPassword = new("wrong_password", "The current password is not correct.");
    public static readonly ApiError DemoAccount =
        new("demo_account", "The demo account is shared, so it cannot be changed or deleted.");
    public static readonly ApiError AccountNotDeleted = new(
        "account_not_deleted",
        "The account was not deleted, because the reading service did not answer. Try again in a moment.");

    public static readonly ApiError ApiKeyNameInvalid =
        new("api_key_name_invalid", "A key needs a name of 1-60 characters.");
    public static readonly ApiError WebhookUrlInvalid = new(
        "webhook_url_invalid",
        "The address must start with https://, use the standard port and be on the public internet.");

    public static ApiError TooManyApiKeys(int max) =>
        new("too_many_api_keys", $"An account can have at most {max} API keys.", Of(("max", max)));

    public static ApiError TooManyWebhooks(int max) =>
        new("too_many_webhooks", $"An account can have at most {max} webhooks.", Of(("max", max)));

    public static ApiError PasswordLength(int min) =>
        new("password_length", $"Password must be at least {min} characters long.", Of(("min", min)));

    public static ApiError AccountInUse(string fileName) => new(
        "account_in_use",
        $"Someone is editing '{fileName}' in one of your folders. Try again when they are done.",
        Of(("file", fileName)));

    // Folders
    public static readonly ApiError FolderNotFound = new("folder_not_found", "Folder not found.");
    public static readonly ApiError FolderNameInvalid = new(
        "folder_name_invalid", "Folder name must be 1-80 characters and cannot contain '..', '/', or '\\'.");
    public static readonly ApiError FolderNameNeedsLetter =
        new("folder_name_needs_letter", "Folder name must contain at least one alphanumeric character.");
    public static readonly ApiError FolderExists =
        new("folder_exists", "You already have a folder with this name.");
    public static readonly ApiError FolderOwnerOnly =
        new("folder_owner_only", "Only the folder's owner can do that.");
    public static readonly ApiError MemberNotFound =
        new("member_not_found", "No account has that username or email.");

    public static readonly ApiError CustomFieldNotFound =
        new("custom_field_not_found", "This field no longer exists.");
    public static readonly ApiError CustomFieldInvalid = new(
        "custom_field_invalid",
        "A field needs a name of 1-60 characters, a type, and up to 10 labels of at most 80 characters with a letter or digit.");
    public static readonly ApiError CustomFieldExists =
        new("custom_field_exists", "This folder already has a field with this name.");

    public static ApiError TooManyCustomFields(int max) => new(
        "too_many_custom_fields", $"A folder can have at most {max} fields.", Of(("max", max)));

    public static ApiError FolderInUse(string fileName) => new(
        "folder_in_use",
        $"'{fileName}' in this folder is currently locked by another user.",
        Of(("file", fileName)));

    public static ApiError MemberExists(string username) => new(
        "member_exists", $"{username} already has access to this folder.", Of(("username", username)));

    // Documents
    public static readonly ApiError DocumentNotFound = new("document_not_found", "Document not found.");
    public static readonly ApiError DocumentBeingRead =
        new("document_being_read", "This document is still being read. Try again when it is ready.");
    public static readonly ApiError DocumentLocked =
        new("document_locked", "Document is currently locked by another user.");
    public static readonly ApiError FileRequired = new("file_required", "At least one file is required.");
    public static readonly ApiError LanguageHintTooLong =
        new("language_hint_too_long", "Language hint is too long.");
    public static readonly ApiError LinesRequired = new("lines_required", "Lines payload is required.");
    public static readonly ApiError FieldsRequired = new("fields_required", "At least one field is required.");
    public static readonly ApiError TypeInvalid =
        new("type_invalid", "ConfirmedType must be IdCard, Document, Form, or Invoice.");
    public static readonly ApiError LineNotFound =
        new("line_not_found", "This line no longer exists. The document may have been read again.");
    public static readonly ApiError ClassifyFailed =
        new("classify_failed", "AI engine failed while classifying updated text.");
    public static readonly ApiError SampleFailed =
        new("sample_failed", "AI engine failed while recording active learning sample.");

    public static ApiError Duplicate(string fileName, string existingName, string folderName) => new(
        "duplicate",
        $"'{fileName}' is already in the folder '{folderName}'"
            + (existingName == fileName ? "." : $" as '{existingName}'."),
        Of(("file", fileName), ("existing", existingName), ("folder", folderName)));

    public static ApiError FieldNotEditable(string name) =>
        new("field_not_editable", $"The field '{name}' cannot be edited.", Of(("field", name)));

    public static ApiError FieldTooLong(int max) =>
        new("field_too_long", $"A field can hold at most {max} characters.", Of(("max", max)));

    // Files
    public static readonly ApiError FileEmpty = new("file_empty", "File is empty.");

    public static ApiError FileTooLarge(long maxBytes) => new(
        "file_too_large", $"File exceeds the maximum allowed size of {maxBytes / 1024 / 1024} MB.",
        Of(("max", maxBytes / 1024 / 1024)));

    public static ApiError FileTypeUnsupported(string extension) => new(
        "file_type_unsupported",
        $"Unsupported file extension '{extension}'. Allowed: .png, .jpg, .jpeg, .webp, .tiff, .tif, .pdf.",
        Of(("extension", extension)));

    public static ApiError FileTypeMismatch(string extension) => new(
        "file_type_mismatch", $"File signature does not match declared extension '{extension}'.",
        Of(("extension", extension)));

    // Export
    public static readonly ApiError ExportFormat =
        new("export_format", "Export format must be 'json', 'md', 'txt', 'pdf', or 'xlsx'.");
    public static readonly ApiError FolderExportFormat =
        new("folder_export_format", "Folder export format must be 'csv' or 'xlsx'.");
    public static readonly ApiError NoTables =
        new("no_tables", "No tables were found in this document.");

    public static readonly ApiError PdfNotRead =
        new("pdf_not_read", "This document has not been read yet, so there is no text to put in a PDF.");
    public static readonly ApiError OriginalMissing =
        new("original_missing", "The original file is missing from storage.");
    public static readonly ApiError PdfFailed =
        new("pdf_failed", "The PDF could not be made. Try again in a moment.");

    // Search and model
    public static readonly ApiError MetricsUnavailable =
        new("metrics_unavailable", "AI engine metrics unavailable.");
    public static readonly ApiError RetrainFailed = new("retrain_failed", "AI engine retrain failed.");

    public static ApiError SearchTooShort(int min) =>
        new("search_too_short", $"Type at least {min} characters to search.", Of(("min", min)));

    private static Dictionary<string, object> Of(params (string Name, object Value)[] args) =>
        args.ToDictionary(a => a.Name, a => a.Value);
}
