// 백엔드 테스트 빌드 전용 대체 클래스.
// Program.cs가 MainForm을 참조하지만, 테스트는 프론트엔드 파일(MainForm.cs, Controls.cs) 없이 컴파일해서
// 프론트엔드 작업 상태와 무관하게 백엔드만 검증한다.
namespace MemDoctor
{
    class MainForm : System.Windows.Forms.Form
    {
        public MainForm(string screenshotDir) { }
    }
}
