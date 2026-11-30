using Autodesk.Revit.DB;
using System.IO;
using System.Reflection;

namespace HQPRVTAI.Infrastructure;

/// <summary>
/// Load family (.rfa) được nhúng trong EmbeddedResource của add-in vào project.
/// Phải gọi bên trong một Transaction đang mở (tức là bên trong Execute() của Service).
/// </summary>
public static class FamilyResourceLoader
{
    /// <summary>
    /// Trả về family đã có trong project (theo tên), nếu chưa có thì load từ resource.
    /// </summary>
    /// <param name="doc">Document hiện hành.</param>
    /// <param name="resourceName">LogicalName của resource, ví dụ "HQPRVTAI.Resources.M_Rebar_Tag.rfa".</param>
    /// <param name="familyName">Tên family sau khi load (bằng tên file .rfa, không có đuôi).</param>
    /// <param name="error">Thông báo lỗi khi trả về null.</param>
    public static Family? GetOrLoad(Document doc, string resourceName, string familyName, out string? error)
    {
        error = null;

        Family? existing = FindFamily(doc, familyName);
        if (existing != null) return existing;

        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            error = $"Không tìm thấy resource: {resourceName}";
            return null;
        }

        // Tên file tạm phải trùng tên family, vì Revit đặt tên family theo tên file.
        string tempDir = Path.Combine(Path.GetTempPath(), "HQPRVTAI");
        Directory.CreateDirectory(tempDir);
        string tempPath = Path.Combine(tempDir, familyName + ".rfa");

        using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write))
        {
            stream.CopyTo(fileStream);
        }

        if (doc.LoadFamily(tempPath, new KeepExistingFamilyLoadOptions(), out Family family) && family != null)
            return family;

        // LoadFamily trả về false khi family đã tồn tại → tìm lại theo tên.
        existing = FindFamily(doc, familyName);
        if (existing != null) return existing;

        error = $"Không load được family: {familyName}";
        return null;
    }

    private static Family? FindFamily(Document doc, string familyName) =>
        new FilteredElementCollector(doc)
            .OfClass(typeof(Family))
            .Cast<Family>()
            .FirstOrDefault(f => f.Name.Equals(familyName, StringComparison.OrdinalIgnoreCase));

    private sealed class KeepExistingFamilyLoadOptions : IFamilyLoadOptions
    {
        public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
        {
            overwriteParameterValues = false;
            return false;
        }

        public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
        {
            source = FamilySource.Project;
            overwriteParameterValues = false;
            return false;
        }
    }
}
