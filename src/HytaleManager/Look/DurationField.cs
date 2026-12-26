namespace HytaleManager;

/// <summary>A time in minutes, hours or days.</summary>
internal sealed class DurationField : Row
{
    private static readonly int[] Units = [1, 60, 1440];
    private readonly NumberField _number;
    private readonly Choice _unit;
    private readonly int _least;

    public event Action? ValueChanged;

    /// <param name="least">The least minutes.</param>
    public DurationField(string name, int least)
    {
        _least = least;
        _number = new NumberField(name, 1, 9999);
        _unit = new Choice(T("Unit"), T("minutes"), T("hours"), T("days")) { Wide = 120 };
        BackColor = Theme.Card;
        Controls.AddRange([_number, _unit]);
        _number.ValueChanged += Take;
        _unit.Chosen += _ => Take();
    }

    public int Minutes
    {
        get;
        set
        {
            field = Math.Clamp(value, _least, Most);
            var unit = Array.FindLastIndex(Units, u => field % u == 0);
            if (field / Units[unit] > 9999) return;
            _number.Value = field / Units[unit];
            _unit.Set([(T("minutes"), null), (T("hours"), null), (T("days"), null)], unit);
        }
    }

    /// <summary>A year.</summary>
    public const int Most = 365 * 1440;

    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); _number.Enabled = _unit.Enabled = Enabled; }

    private void Take()
    {
        var before = Minutes;
        // The unit that was chosen stays: 120 minutes don't turn into 2 hours while somebody types.
        var minutes = (int)Math.Clamp((long)_number.Value * Units[_unit.Selected], _least, Most);
        if (minutes != _number.Value * Units[_unit.Selected]) Minutes = minutes; else SetQuietly(minutes);
        if (minutes != before) ValueChanged?.Invoke();
    }

    private void SetQuietly(int minutes)
    {
        var (number, unit) = (_number.Value, _unit.Selected);
        Minutes = minutes;
        _number.Value = number;
        _unit.Set([(T("minutes"), null), (T("hours"), null), (T("days"), null)], unit);
    }

    public static string TextOf(int minutes) => minutes % 1440 == 0 ? T($"{minutes / 1440} days") : minutes % 60 == 0 ? T($"{minutes / 60} hours") : T($"{minutes} minutes");
}
