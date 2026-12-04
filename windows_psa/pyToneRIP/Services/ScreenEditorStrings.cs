namespace pyToneRIP.Services
{
    internal class ScreenEditorUiException : System.Exception
    {
        internal ScreenEditorUiException(string message):base(message) { }
    }
    internal static class ScreenEditorStrings
    {
        internal static string Algorithm(string id)
        {
            string key;
            switch(id)
            {
                case "AM Rosette":key="Classic";break;
                case "Hybrid AM/FM":key="Hybrid";break;
                case "AM Rosette / CV&C (2020)":return "CV&C (2020)";
                case "Uniform Rosette":key="Uniform";break;
                case "Lattice-Based Screen Set":key="Lattice";break;
                case "Lattice-Based Screen Set / 2016":return LocalizationService.Get("ScreenEditor.Algorithm.Lattice")+" / IEEE 2016";
                case "Rational Supercell AM":key="Rational";break;
                case "Precision Rosette AM":key="Precision";break;
                case "Adaptive Precision AM":key="Adaptive";break;
                case "Balanced Rosette AM":key="Balanced";break;
                default:return id;
            }
            return LocalizationService.Get("ScreenEditor.Algorithm."+key);
        }
    }
}
