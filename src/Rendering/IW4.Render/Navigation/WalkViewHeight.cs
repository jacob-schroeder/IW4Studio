namespace IW4.Render.Navigation;

// TU1.14 0x21A80 samples percent/height pairs in the four tables at 0x731D04.
// A full stand-to-prone transition passes through the crouched eye height.
internal sealed class WalkViewHeight
{
    internal const float Standing = 60;
    internal const float Crouched = 40;
    internal const float Prone = 11;
    private static readonly (int Percent, float Height)[] ToProne =
        [(0, 40), (11, 38), (22, 33), (34, 25), (45, 16), (50, 15), (55, 16), (70, 18), (90, 17), (100, 11)];
    private static readonly (int Percent, float Height)[] FromStanding =
        [(0, 60), (1, 59.5f), (4, 58.5f), (30, 56), (80, 44), (90, 41.5f), (95, 40.5f), (100, 40)];
    private static readonly (int Percent, float Height)[] FromProne =
        [(0, 11), (5, 10), (30, 21), (50, 25), (67, 31), (83, 34), (100, 40)];
    private static readonly (int Percent, float Height)[] ToStanding =
        [(0, 40), (5, 40.5f), (10, 41.5f), (20, 44), (70, 56), (96, 58.5f), (99, 59.5f), (100, 60)];
    private float _start;
    private float _target;
    private float _progress;

    internal float Height { get; private set; } = Standing;

    internal void Reset() => Height = _target = Standing;

    internal void Advance(WalkStance stance, float seconds)
    {
        float goal = stance switch
        {
            WalkStance.Crouched => Crouched,
            WalkStance.Prone => Prone,
            _ => Standing
        };
        if (goal == Height && _target == goal) return;
        float target = (goal - Crouched) * (Height - Crouched) < 0 ? Crouched : goal;
        if (target != _target)
        {
            _target = target;
            _start = Height;
            _progress = 0;
        }
        if (_start == _target) return;

        var curve = _target == Standing ? ToStanding : _target == Prone ? ToProne :
            _start > Crouched ? FromStanding : FromProne;
        float span = _target - curve[0].Height;
        // 0x216E8 gives 200 ms to stand/crouch and 400 ms to crouch/prone.
        float duration = _start < Crouched || _target < Crouched ? 0.4f : 0.2f;
        _progress += seconds / duration * MathF.Abs(span / (_target - _start));
        if (_progress >= 1)
        {
            Height = _target;
            return;
        }

        float percent = _progress * 100;
        for (int i = 1; i < curve.Length; i++)
        {
            var (end, height) = curve[i];
            if (percent > end) continue;
            var (begin, previous) = curve[i - 1];
            float sample = float.Lerp(previous, height, (percent - begin) / (end - begin));
            // Reverse a partial transition from its current height without snapping.
            Height = float.Lerp(_start, _target, (sample - curve[0].Height) / span);
            return;
        }
    }
}
