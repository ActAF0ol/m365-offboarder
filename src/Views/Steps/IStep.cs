using System;
using System.Threading.Tasks;

namespace M365Offboarder.Views.Steps
{
    /// Each step is a UserControl implementing this. OffboardPage draws the stepper, the client banner and the footer (Back / primary button).
    public interface IStep
    {
        string PrimaryText { get; }         // e.g. "Choose what to do", "Offboard 2 people". Null hides the primary button.
        bool PrimaryIsDanger { get; }
        bool CanContinue { get; }
        bool CanGoBack { get; }
        event Action StateChanged;          // any of the above changed
        void OnEnter();                     // the step became visible
        Task<bool> OnPrimaryAsync();        // true = move to the next step
    }
}
