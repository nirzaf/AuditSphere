using System.IO.Compression;
using System.Xml;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using OpenMcdf;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using StbImageSharp;

namespace AuditSphereOps.Application.Acceptance;

/// <summary>Conservative structural validation for untrusted question evidence. Original bytes are retained.</summary>
public static class AcceptanceEvidenceFile
{
  public const int MaxBytes = 10 * 1024 * 1024;
  private const long MaxPixels = 16_000_000;
  public const string Pdf = "application/pdf";
  public const string Doc = "application/msword";
  public const string Docx = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
  public const string Jpeg = "image/jpeg";
  public const string Png = "image/png";

  public static string? Validate(string fileName, byte[] bytes)
  {
    if (fileName.Length is < 5 or > 255 || fileName.Contains('/') || fileName.Contains('\\') ||
        fileName.Contains("..", StringComparison.Ordinal) || fileName.Any(char.IsControl) ||
        bytes.Length is < 1 or > MaxBytes) return null;
    try
    {
      using var stream = new MemoryStream(bytes, writable: false);
      switch (Path.GetExtension(fileName).ToLowerInvariant())
      {
        case ".pdf":
          if (!bytes.AsSpan().StartsWith("%PDF-"u8)) return null;
          using (var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import))
          {
            if (pdf.PageCount < 1 || pdf.SecuritySettings.IsEncrypted) return null;
            foreach (var obj in pdf.Internals.GetAllObjects())
              if (obj is PdfDictionary dictionary && UnsafePdfDictionary(dictionary, 0)) return null;
          }
          return Pdf;
        case ".doc":
          if (!bytes.AsSpan().StartsWith(new byte[] { 0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1 })) return null;
          using (var root = RootStorage.Open(stream, StorageModeFlags.StrictValidation | StorageModeFlags.LeaveOpen))
          {
            var entries = root.EnumerateEntries().Take(1025).ToArray();
            if (entries.Length > 1024 || entries.Any(e => e.Name.Contains("VBA", StringComparison.OrdinalIgnoreCase) ||
                e.Type == EntryType.Storage && !e.Name.Equals("ObjectPool", StringComparison.OrdinalIgnoreCase))) return null;
            if (root.TryOpenStorage("ObjectPool", out var objects))
            {
              if (objects.EnumerateEntries().Any()) return null;
            }
            using var word = root.OpenStream("WordDocument");
            Span<byte> fib = stackalloc byte[12];
            if (word.Read(fib) != fib.Length || fib[0] != 0xec || fib[1] != 0xa5 || (fib[11] & 1) != 0) return null;
            using var table = root.OpenStream((fib[11] & 2) != 0 ? "1Table" : "0Table");
            if (table.Length == 0) return null;
          }
          return Doc;
        case ".docx":
          if (!bytes.AsSpan().StartsWith("PK\x03\x04"u8)) return null;
          using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
          {
            if (zip.Entries.Count > 1024 || zip.Entries.Sum(e => e.Length) > 40 * 1024 * 1024L ||
                zip.Entries.Select(e => e.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != zip.Entries.Count)
              return null;
            foreach (var entry in zip.Entries)
            {
              var name = entry.FullName;
              if (name.Contains("..", StringComparison.Ordinal) || name.Contains('\\') ||
                  name.Contains("vba", StringComparison.OrdinalIgnoreCase) ||
                  name.Contains("embeddings/", StringComparison.OrdinalIgnoreCase) ||
                  name.Contains("activeX", StringComparison.OrdinalIgnoreCase) ||
                  !(name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                    name.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))) return null;
              if (name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))
              {
                using var entryStream = entry.Open();
                using var reader = XmlReader.Create(entryStream, new XmlReaderSettings
                { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 40 * 1024 * 1024 });
                while (reader.Read())
                {
                  if (reader.NodeType != XmlNodeType.Element) continue;
                  if (reader.LocalName == "Relationship" &&
                      string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) return null;
                  if (reader.LocalName == "instrText" && UnsafeWordField(reader.ReadElementContentAsString()) ||
                      reader.LocalName == "fldSimple" && UnsafeWordField(reader.GetAttribute("instr", "http://schemas.openxmlformats.org/wordprocessingml/2006/main") ?? "")) return null;
                }
              }
            }
          }
          stream.Position = 0;
          using (var word = WordprocessingDocument.Open(stream, false))
          {
            if (word.DocumentType != WordprocessingDocumentType.Document || word.MainDocumentPart?.Document?.Body is null) return null;
          }
          return Docx;
        case ".jpg":
        case ".jpeg":
        case ".png":
          var png = Path.GetExtension(fileName).Equals(".png", StringComparison.OrdinalIgnoreCase);
          if (png ? !bytes.AsSpan().StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
                    !bytes.AsSpan().EndsWith(new byte[] { 0, 0, 0, 0, 73, 69, 78, 68, 174, 66, 96, 130 })
                  : !bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xd8, 0xff }) ||
                    !bytes.AsSpan().EndsWith(new byte[] { 0xff, 0xd9 })) return null;
          var info = ImageInfo.FromStream(stream);
          if (info is null || info.Value.Width <= 0 || info.Value.Height <= 0 ||
              (long)info.Value.Width * info.Value.Height > MaxPixels) return null;
          stream.Position = 0;
          var image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
          return image.Width == info.Value.Width && image.Height == info.Value.Height ? png ? Png : Jpeg : null;
        default: return null;
      }
    }
    catch (Exception) { return null; } // Malformed or unsupported input fails closed.
  }

  private static bool UnsafeWordField(string value) =>
    new[] { "DDE", "INCLUDETEXT", "INCLUDEPICTURE", "LINK", "EMBED" }
      .Any(x => value.TrimStart().StartsWith(x, StringComparison.OrdinalIgnoreCase));

  private static bool UnsafePdfDictionary(PdfDictionary dictionary, int depth)
  {
    if (depth > 64) return true;
    if (dictionary.Elements.GetName("/S") is "/JavaScript" or "/Launch" or "/SubmitForm" or "/ImportData" or "/GoToR" or "/URI")
      return true;
    foreach (var key in dictionary.Elements.Keys)
      if (key is "/JavaScript" or "/JS" or "/OpenAction" or "/AA" or "/Launch" or "/EmbeddedFiles" or
          "/RichMedia" or "/XFA" or "/SubmitForm" or "/ImportData" or "/AcroForm") return true;
    // Indirect dictionaries are visited through GetAllObjects.
    foreach (var value in dictionary.Elements.Values)
      if (value is PdfDictionary child && UnsafePdfDictionary(child, depth + 1) ||
          value is PdfSharp.Pdf.PdfArray array && UnsafePdfArray(array, depth + 1)) return true;
    return false;
  }

  private static bool UnsafePdfArray(PdfArray array, int depth)
  {
    if (depth > 64) return true;
    foreach (var value in array.Elements)
      if (value is PdfDictionary dictionary && UnsafePdfDictionary(dictionary, depth + 1) ||
          value is PdfArray child && UnsafePdfArray(child, depth + 1)) return true;
    return false;
  }
}
