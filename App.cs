using Autodesk.Revit.UI;
using System.Reflection;
using HQPRVTAI.Infrastructure;
using HQPRVTAI.Features.BeamLongitudinalSection;
using HQPRVTAI.Features.AddBeamSectionDimension;
using HQPRVTAI.Features.BeamRebarTag;

namespace HQPRVTAI
{
    public class App : IExternalApplication
    {
        private const string TabName = "HQPRVTAI";

        private const string PanelName1 = "Beam Longitudinal Section View";
        private const string PanelName2 = "Add Beam Section Dimension";

        public static IServiceProvider? Services { get; private set; }

        public Result OnShutdown(UIControlledApplication application)
        {
            return Result.Succeeded;
        }

        public Result OnStartup(UIControlledApplication application)
        {
            try
            {
                Services = DependencyInjection.BuildServiceProvider();

                CreateRibbon(application);

                return Result.Succeeded;
            }
            catch (Exception ex)
            {
                TaskDialog.Show("Lỗi khởi tạo Addin", ex.Message);
                return Result.Failed;
            }
        }
        private static void CreateRibbon(UIControlledApplication application)
        {
            application.CreateRibbonTab(TabName);
            RibbonPanel panel = application.CreateRibbonPanel(TabName, PanelName1);
            string dll = Assembly.GetExecutingAssembly().Location;

            panel.AddItem(new PushButtonData(
                name: nameof(BeamLongitudinalSectionShow),
                text: "Beam\nLongitudinal Section",
                assemblyName: dll,
                className: typeof(BeamLongitudinalSectionShow).FullName!)
            {
                ToolTip = "Tạo section view dọc theo dầm đã chọn.",
                LongDescription = "Chọn dầm → nhấn nút → điều chỉnh thông số trong dialog → xác nhận."
            });

            panel.AddItem(new PushButtonData(
                name: nameof(AddBeamSectionDimensionShow),
                text: "Add Beam\nSection Dim",
                assemblyName: dll,
                className: typeof(AddBeamSectionDimensionShow).FullName!)
            {
                ToolTip = "Dim dầm trong mặt cắt dọc: mặt cột, nhịp thông thủy, dim tổng và chiều cao dầm.",
                LongDescription = "Mở mặt cắt dọc dầm → nhấn nút → chọn loại dim → chọn dầm. " +
                                  "Dim bám vào mặt cột và mặt dầm thật nên tự cập nhật khi mô hình thay đổi."
            });

            panel.AddItem(new PushButtonData(
                name: nameof(BeamRebarTagShow),
                text: "Beam\nRebar Tag",
                assemblyName: dll,
                className: typeof(BeamRebarTagShow).FullName!)
            {
                ToolTip = "Tag thép dọc và thép đai của dầm trong view hiện hành.",
                LongDescription = "Tự load family M_Rebar_Tag từ add-in nếu project chưa có → chọn dầm → tag."
            });

            // ── Thêm feature mới: panel.AddItem(...) tại đây ──────────────────
        }
    }
}
