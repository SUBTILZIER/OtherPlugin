namespace AutomationStudioWpf.Graph;

public enum NodeKind
{
    Start,
    FindImage,
    MouseClick,
    Delay,
    MouseMove,
    Keyboard,
    ScrollWheel,
    Reroute,
    If,
    ForLoop,
    WhileLoop,
    ToDo,
    StartProgram,
    PrintLog,
    SelectWindow,
    GetMousePosition,
    KeyChord,
    WaitImage,
    WaitImageDisappear,
    Compare,
    BooleanAnd,
    BooleanOr,
    BooleanNot,
    StringConcat,
    WaitWindow,
    CloseWindow,
    WindowExists,
    GetForegroundWindow,
    Comment,
    SaveScreenshot,
    ShowMessage,
    FunctionEntry,
    FunctionReturn,
    FunctionCall,
    CustomEvent,
    CustomEventCall,
    MultiThread,
    GetVariable,
    SetVariable,
    RandomInteger,
    RandomFloat,
    RandomChance,
    IntegerConstant,
    FloatConstant,
    MathAdd,
    MathSubtract,
    MathMultiply,
    MathDivide,
    MathModulo,
    MathAbs,
    MathMin,
    MathMax,
    MathClamp,
    InRange,
    MathLerp,
    MathRound,
    MathFloor,
    MathCeiling,
    MakePoint,
    RandomSteppedInteger,
    MapRangeClamped,
    NormalizeRange,
    SnapToStep,
    MathTruncate,
    SelectInteger,
    SelectFloat,
    // 1.4 data-only tools. Append only: older projects can contain numeric IDs.
    FormatText,
    TextLiteral,
    SelectText,
    TextLength,
    TextIsEmpty,
    TextContains,
    TextStartsWith,
    TextEndsWith,
    TextFind,
    TextReplace,
    TextTrim,
    TextUpper,
    TextLower,
    TextLeft,
    TextRight,
    TextMid,
    TextBetween,
    TextSplit,
    TextJoin,
    TextIsNumeric,
    TextToInt,
    TextToFloat,
    ArrayLength,
    ArrayIsValid,
    ArrayGetText,
    ArrayGetPoint,
    BreakPoint,
    OffsetPoint,
    PointDistance,
    PointInRect,
    MakeColor,
    BreakColor,
    FileName,
    DirectoryName,
    CombinePath,
    Now,
    MathSquare,
    MathSqrt,
    MathPower,
    MathSafeDivide,
    MathRemainder,
    MathFraction,
    MathSign,
    MathNearlyEqual,
    MathHypot,
    MapRangeUnclamped,
    MathSmoothStep,
    MathSin,
    MathCos,
    MathTan,
    MathAtan2,
    ToRadians,
    ToDegrees,
    MathExp,
    MathLog,
    SecondsToMs,
    ArrayRandomText,
    ArrayRandomPoint,
    PathExtension,
    DurationText,
    // 1.5: append only. Numeric values in 1.4 projects remain unchanged.
    ForRange,
    ForEachLoop,
    LoopBreak,
    LoopContinue,
    IntegerToFloat,
    IntegerAdd,
    IntegerSubtract,
    IntegerMultiply,
    IntegerDivide,
    ArrayLiteral,
    MakeArray,
    ArrayLastIndex,
    ArrayIsEmpty,
    ArrayGet,
    ArrayRandom,
    ArrayAdd,
    ArrayAppend,
    ArrayInsert,
    ArraySet,
    ArrayRemoveAt,
    ArrayFind,
    ArrayContains,
    ArrayReverse,
    ArraySlice,
    ArrayClear,
    // 1.8: keep the 1.7 numeric IDs and the legacy Compare contract intact.
    IntegerGreater, IntegerGreaterEqual, IntegerLess, IntegerLessEqual, IntegerEqual, IntegerNotEqual,
    FloatGreater, FloatGreaterEqual, FloatLess, FloatLessEqual, FloatEqual, FloatNotEqual,
    IntegerInRange, IntegerNotInRange, FloatNotInRange, IntegerIsZero, FloatIsZero, FloatNearlyZero,
    IntegerMin, IntegerMax, IntegerClamp, IntegerAbs, IntegerEven, IntegerOdd, IntegerMultiple,
    IntegerAnd, IntegerOr, IntegerXor, IntegerNot, IntegerPowerOfTwo,
    FloatLogBase, MathAsin, MathAcos, MathAtan, NormalizeAngle, DeltaAngle,
    EaseInOut, InterpTo, InterpConstant, MillisecondsToSeconds,
    RandomBoolean, StreamInteger, StreamFloat, StreamBoolean,
    BooleanEqual, BooleanNotEqual, BooleanXor, BooleanNand, BooleanNor, BooleanLiteral,
    IntegerToBoolean, BooleanToInteger, IntegerToText, FloatToText, BooleanToText,
    PointToText, TextToPoint, ColorToText, TextToColor, TextToBoolean,
    TextEqual, TextNotEqual, TextEqualIgnoreCase, TextNotEqualIgnoreCase, TextIsBlank, TextNotContains,
    TextReverse, TextLeftPad, TextRightPad, TextSplitPair,
    SelectBoolean, SelectPoint, SelectColor, SelectRect, SelectImage, SelectWindowValue, SelectDate, SelectArray,
    PointEqual, PointNearlyEqual, PointSubtract, PointLerp, PointAngle,
    MakeRect, BreakRect, RectCenter, ColorEqual, ColorNearlyEqual, ColorDistance, ColorLerp,
    FileExists, DirectoryExists,
    ArrayAddUnique, ArrayRemoveItem, ArraySwap, ArrayShuffle, ArraySort, ArrayUnique, ArrayEqual,
    IntegerArraySum, FloatArraySum, IntegerArrayAverage, FloatArrayAverage,
    IntegerArrayMin, IntegerArrayMax, FloatArrayMin, FloatArrayMax,
    Sequence, SwitchInteger, SwitchString, DoOnce, DoN, FlipFlop, Gate, MultiGate, WaitUntil,
    Increment, Decrement,
    IntegerWrap, FloatWrap, IntegerSign, StreamChance, PiConstant, TauConstant,
    PointAdd, PointScale, PointRotate, PointDot, PointCross, PointDistanceSquared, RectIntersects,
    UtcNow, MakeDate, BreakDate, DateAddSeconds, DateDiffSeconds, TextToDate,
}

public enum GraphAssetKind
{
    EventGraph,
    Function,
}

public enum GraphEntryRole
{
    MainEvent,
    AuxiliaryEvent,
}

public enum GraphParameterType
{
    Boolean,
    Vector2D,
    Float,
    Vector3D,
    Vector4D,
    ImageAsset,
    String,
    // Float was serialized as a text pin through 1.2; leave that contract
    // intact and append native numeric argument types.
    Integer,
    Real,
    Array,
    StringArray,
    IntegerArray,
    FloatArray,
    BooleanArray,
    PointArray,
    ColorArray,
    // Append-only: legacy Float/ImageAsset remain text contracts.
    Color, Rect, Image, Window, DateTime,
    RectArray, ImageArray, WindowArray, DateTimeArray,
}

public enum PinDirection
{
    Input,
    Output,
}

public enum PinKind
{
    Execution,
    Boolean,
    Vector2D,
    String,
    Integer,
    Float,
    Color,
    Rect,
    Image,
    Window,
    Array,
    DateTime,
    StringArray,
    IntegerArray,
    FloatArray,
    BooleanArray,
    PointArray,
    ColorArray,
    RectArray, ImageArray, WindowArray, DateTimeArray,
}

public enum VariableScope { Local, Script }

public enum ExecutionPinRole
{
    Normal,
    Completion,
    Failure,
}

public enum MouseButton
{
    Left,
    Right,
    Middle,
    XButton1,
    XButton2,
}

public enum PressReleaseMode
{
    Press,
    Release,
    Click,
}

public enum ScrollWheelAction
{
    Press,
    Release,
    ScrollForward,
    ScrollBackward,
}

public enum ProgramStartFailureAction
{
    None,
    Retry,
}

public enum WhileLoopMode
{
    Infinite,
    Finite,
}

public enum WindowInputMode
{
    Manual,
    Auto,
    ExePath,
}

public enum ImageMatchAlgorithm { Auto, Structure, Color }

public enum ImageSearchSourceMode
{
    ManualImage,
    RealtimeScreenshot,
    Invalid = -1,
}

internal static class ImageSearchSources
{
    internal const string Error = "查找源无效，请重新选择本地图片或实时截屏。";

    // An omitted source in an old graph meant a screen. A damaged explicit
    // choice must not silently opt into capture. Enum.TryParse also accepts
    // undefined numbers and comma-separated combinations, so be explicit.
    internal static ImageSearchSourceMode Parse(string? raw)
    {
        string? value = raw?.Trim();
        if (value is null or "" or "1" ||
            value.Equals(nameof(ImageSearchSourceMode.RealtimeScreenshot), StringComparison.OrdinalIgnoreCase))
            return ImageSearchSourceMode.RealtimeScreenshot;
        return value == "0" || value.Equals(nameof(ImageSearchSourceMode.ManualImage), StringComparison.OrdinalIgnoreCase)
            ? ImageSearchSourceMode.ManualImage : ImageSearchSourceMode.Invalid;
    }

    internal static bool IsValid(ImageSearchSourceMode mode) =>
        mode is ImageSearchSourceMode.ManualImage or ImageSearchSourceMode.RealtimeScreenshot;
}

public enum CompareOperator
{
    Equal,
    NotEqual,
    Contains,
    GreaterThan,
    LessThan,
    GreaterOrEqual,
    LessOrEqual,
}

public enum VirtualKeyCode
{
    A, B, C, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
    Enter, Escape, Space, Tab, Backspace, CapsLock,
    Shift, Control, Alt,
    LShift, RShift, LControl, RControl, LAlt, RAlt,
    Left, Up, Right, Down,
    Insert, DeleteKey, Home, End, PageUp, PageDown,
    PrintScreen, ScrollLock, Pause,
    NumPad0, NumPad1, NumPad2, NumPad3, NumPad4, NumPad5, NumPad6, NumPad7, NumPad8, NumPad9,
    Add, Subtract, Multiply, Divide, Decimal,
    Oem1, Oem2, Oem3, Oem4, Oem5, Oem6, Oem7, Oem8,
    LWin, RWin, Apps,
}
