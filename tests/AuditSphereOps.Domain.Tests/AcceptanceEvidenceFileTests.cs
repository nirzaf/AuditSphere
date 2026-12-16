using System.IO.Compression;
using AuditSphereOps.Application.Acceptance;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace AuditSphereOps.Domain.Tests;

public sealed class AcceptanceEvidenceFileTests
{
  private static byte[] Fixture(string name) =>
    File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "AcceptanceEvidence", name));

  [Fact]
  public void AcceptsSupportedFormatsAndRejectsDisguisedOrActiveContent()
  {
    using var stream = new MemoryStream();
    using (var word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
    {
      var main = word.AddMainDocumentPart();
      main.Document = new W.Document(new W.Body(new W.Paragraph(new W.Run(new W.Text("Synthetic evidence")))));
      main.Document.Save();
    }
    var docx = stream.ToArray();
    var samples = new (string Name, byte[] Bytes, string Mime)[]
    {
      ("sample.pdf", CompletionTestFixtures.SignedPdf(), AcceptanceEvidenceFile.Pdf),
      ("sample.doc", Fixture("empty.doc"), AcceptanceEvidenceFile.Doc),
      ("sample.docx", docx, AcceptanceEvidenceFile.Docx),
      ("sample.jpg", Fixture("sample.jpg"), AcceptanceEvidenceFile.Jpeg),
      ("sample.jpeg", Fixture("sample.jpg"), AcceptanceEvidenceFile.Jpeg),
      ("sample.png", Fixture("sample.png"), AcceptanceEvidenceFile.Png)
    };
    foreach (var sample in samples)
    {
      Assert.Equal(sample.Mime, AcceptanceEvidenceFile.Validate(sample.Name, sample.Bytes));
      Assert.Null(AcceptanceEvidenceFile.Validate(sample.Name, "MZ executable"u8.ToArray()));
      Assert.Null(AcceptanceEvidenceFile.Validate(sample.Name, sample.Bytes[..Math.Min(12, sample.Bytes.Length)]));
    }
    Assert.Null(AcceptanceEvidenceFile.Validate("fake.pdf", docx));
    Assert.Null(AcceptanceEvidenceFile.Validate("file.png", new byte[AcceptanceEvidenceFile.MaxBytes + 1]));
    using var modified = new MemoryStream();
    modified.Write(docx);
    modified.Position = 0;
    using (var zip = new ZipArchive(modified, ZipArchiveMode.Update, true))
    using (var writer = new StreamWriter(zip.CreateEntry("word/vbaProject.bin").Open()))
      writer.Write("synthetic active content");
    Assert.Null(AcceptanceEvidenceFile.Validate("macro.docx", modified.ToArray()));
  }
}
