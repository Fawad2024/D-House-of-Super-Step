# Apex.SolePOS.Reporting

Receipts, invoices, PDF reports (PDFsharp/MigraDoc), Excel import/export (ClosedXML) and barcode labels (ZXing.Net).

**Status:** `Branding/BrandLogo.cs` provides the official logo (embedded byte-for-byte) and an aspect-ratio-preserving
`FitWithin` helper that every receipt, invoice, report and the customer display must use. No documents are
rendered yet; packages are added when the reporting phase begins (versions verified in `docs/ARCHITECTURE.md`).
See `docs/IMPLEMENTATION_STATUS.md`.
