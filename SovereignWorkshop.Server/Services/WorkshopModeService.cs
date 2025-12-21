namespace SovereignWorkshop.Server.Services
{
    public enum WorkshopMode
    {
        Mode1,
        Mode2,
        Mode3
    }

    public class WorkshopModeService
    {
        private WorkshopMode _currentMode = WorkshopMode.Mode1;

        // Event fired when mode changes
        public event Action<WorkshopMode>? OnModeChanged;

        public WorkshopMode CurrentMode
        {
            get => _currentMode;
            set
            {
                if (_currentMode == value) return;
                _currentMode = value;
                OnModeChanged?.Invoke(_currentMode);
            }
        }

        public void SetMode(WorkshopMode mode) => CurrentMode = mode;
    }
}