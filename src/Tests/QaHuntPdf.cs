using System.Collections.Generic;
using System.IO;
using System.Text;
using Madara.Client;
using Madara.Shared;
using Xunit;

namespace Madara.Tests
{
    public sealed partial class UiTests
    {
        [Fact]
        public void Qa_a_PDF_export_carries_a_font_that_has_Sinhala_letters()
        {
            string path = Path.Combine(_t.DataDir, "sinhala.pdf");
            Assert.True(ReportExport.Save(new ReportDocument
            {
                Title = "Medicine sales", Sheet = "Sales", Period = "TODAY", Filters = "", Shop = new ShopDto { Name = "Madara" },
                Columns = new[] { "Name" }, Right = new[] { false }, Rows = new List<object[]> { new object[] { QaSeed.Sinhala } }
            }, path));
            string pdf = Encoding.ASCII.GetString(File.ReadAllBytes(path));
            Assert.True(pdf.Contains("Nirmala") || pdf.Contains("Iskoola"), "no embedded font with Sinhala letters");
        }
    }
}
