using p3ppc.progressiveAnalyze.Configuration;
using p3ppc.progressiveAnalyze.Template;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;
using System.Runtime.InteropServices;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;

namespace p3ppc.progressiveAnalyze;

public unsafe class Mod : ModBase
{
    private const int ActionFlags = 0x1C, ActionModel = 0x38, ActionTargets = 0x48, ActionTargetCount = 0xAA;
    private const int ActionSkill = 0xAE, ActionFailed = 0x168, ActionStep = 0x520;
    private const ushort InsertedAction = 0x4;
    private const int MaxTargets = 12;

    private const int UnitModel = 0x38, UnitHitCount = 0x159, UnitResult = 0x15C, UnitDies = 0x160, UnitReflected = 0x164;
    private const int UnitHitFlags = 0x18A, UnitHitSize = 0x1C;
    private const ushort HitKills = 0x10;
    private const int ModelSide = 0xA2, ModelEnemy = 0xA4, ModelInfo = 0xCE0;

    // The panel's unit pointer is garbage unless the panel is live
    private const int ScreenUnit = 0x10;

    private const ushort ResultHit = 1, ResultNull = 0x100, ResultDrain = 0x400;
    private const uint AffinityNull = 1u << 0x18, AffinityRepel = 1u << 0x19, AffinityDrain = 1u << 0x1A;

    private const int EnemyStatsSize = 0x3E, EnemyStatsScan = 0x1E;
    private const byte HideLevel = 0x02, HideHpSp = 0x18, HideAffinities = 0x20, HideSkills = 0x40;
    private const byte HideGeneral = HideLevel | HideHpSp | HideSkills;

    private const int AnalyzedBits = 0x2C * 8;
    private const int KnownBits = 0x1A8 * 8;
    private const int Elements = 10;
    private const int ScreenElements = 9;
    private const uint KnownAffinitiesSaveChunk = 0x21;

    private const int Atlas = 0xF, SlotFrameLeft = 0xDA, SlotFrameRight = 0xDB;
    private const int FirstElementIcon = 0xDF, LastElementIcon = 0xE7, FirstAffinityMark = 0xE9, LastAffinityMark = 0xED;

    private static readonly string[] ElementNames = { "Slash", "Strike", "Pierce", "Fire", "Ice", "Elec", "Wind", "Almighty", "Light", "Dark" };

    private Config _configuration;

    private uint* _analyzed;
    private uint* _known;
    private short* _screenElements;
    private nint _unitTbl;
    private nint _quickAction;
    private nint _battleInfo;
    private const int QuickAnalyze = 0x1000;

    private IHook<ResolveActionDelegate>? _resolveActionHook;
    private IHook<AnalyzeCommandDelegate>? _analyzeCommandHook;
    private IHook<AnalysisScreenDelegate>? _analysisScreenHook;
    private IHook<RenderUISpriteDelegate>? _renderSpriteHook;
    private IHook<LoadSaveChunkDelegate>? _loadSaveChunkHook;
    private IHook<ResetKnownAffinitiesDelegate>? _resetKnownHook;
    private IAsmHook? _completionHook;
    private IReverseWrapper<CompleteAnalysisDelegate>? _completionWrapper;
    private IHook<BattleMenuDelegate>? _battleMenuHook;
    private IHook<EnemyConditionDelegate>? _enemyReflectsHook;
    private UnitCheckDelegate? _unitGone, _unitHasStatus;
    private nint* _battle;
    [ThreadStatic] private static bool _openingQuickPanel;

    private SkillDamageTypeDelegate? _skillDamageType;
    private ApplyAffinityDelegate? _applyAffinity;
    private CompleteAnalysisDelegate? _completeAnalysis;

    private readonly HashSet<ushort> _defeated = new();
    private readonly HashSet<ushort> _completionRefused = new();

    private bool _panelProgressive;
    private ushort _panelEnemy;

    private bool _filtering;
    private ushort _filterEnemy;
    private int _slotStage;
    private bool _slotKnown;

    public Mod(ModContext context)
    {
        _configuration = context.Configuration;
        if (!Utils.Initialise(context.Logger, _configuration, context.ModLoader))
        {
            return;
        }

        if (context.Hooks == null)
        {
            Utils.LogError("Reloaded Hooks is not ready; enable the shared hooks mod.");
            return;
        }

        IReloadedHooks hooks = context.Hooks;

        Utils.SigScan("48 89 74 24 18 48 89 7C 24 20 41 56 48 83 EC 40 48 8B F1 4D 8B F0 48 8D 0D ?? ?? ?? ?? 48 8B FA E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 48 8B 89 F0", "BtlMenuMain", address =>
        {
            _battleMenuHook = hooks.CreateHook<BattleMenuDelegate>(BattleMenu, address).Activate();
        });

        Utils.SigScan("40 53 48 83 EC 20 0F B7 D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? 8B C3 48 C1 E8 05 BA 01 00 00 00", "ClearEnemyAnalyzed", address =>
        {
            _analyzed = (uint*)Utils.GetGlobalAddress(address + 24);
        });

        Utils.SigScan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 33 D2 48 8D 05 ?? ?? ?? ?? 8D 4A 06", "ResetKnownAffinities", address =>
        {
            _known = (uint*)Utils.GetGlobalAddress(address + 21);
            _resetKnownHook = hooks.CreateHook<ResetKnownAffinitiesDelegate>(ResetKnownAffinities, address).Activate();
        });

        Utils.SigScan("40 53 56 57 48 83 EC 20 48 8D 0D ?? ?? ?? ?? 41 8B F8 49 8B D9 8B F2 E8 ?? ?? ?? ?? 81 FE 00 01 00 00", "LoadSaveChunk", address =>
        {
            _loadSaveChunkHook = hooks.CreateHook<LoadSaveChunkDelegate>(LoadSaveChunk, address).Activate();
        });

        Utils.SigScan("48 8D 35 ?? ?? ?? ?? F3 44 0F 10 3D ?? ?? ?? ?? 45 0F 28 D1 45 0F 28 C1", "AnalysisElementTable", address =>
        {
            _screenElements = (short*)Utils.GetGlobalAddress(address + 3);
        });

        Utils.SigScan("48 8B 05 ?? ?? ?? ?? 45 0F B7 F4 49 6B EE 3E F6 44 28 1E 02", "UnitTbl", address =>
        {
            _unitTbl = (nint)Utils.GetGlobalAddress(address + 3);
        });

        Utils.SigScan("40 53 57 41 54 41 55 41 56 48 83 EC 20 48 8B F9 4C 0F BF E2 48 8D 0D ?? ?? ?? ??", "ApplyPassiveAffinityModifier", address =>
        {
            _applyAffinity = hooks.CreateWrapper<ApplyAffinityDelegate>(address, out _);
        });

        // The party AI asks "does an enemy reflect Light/Dark" before Hama/Mudo skills; vanilla reads it without the known check
        Utils.SigScan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 48 83 EC 20 48 8B D9 8B EA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 43 38 48 8B 1D ?? ?? ?? ?? 0F B6 B0 A2 00 00 00 48 8B 9B B0 01 00 00 48 85 DB 74 ?? 0F B6 43 1E 24 09 3C 09 75 ?? 48 8B 7B 38 40 0F B6 C6 F6 D8 1B C9 0F B6 97 A2 00 00 00 83 C1 02 0F A3 D1 73 ?? 48 8B 8F E0 0C 00 00 33 D2 E8 ?? ?? ?? ?? 85 C0 75 ?? 48 8B 8F E0 0C 00 00 BA 00 00 08 00 E8 ?? ?? ?? ?? 85 C0 75 ?? 48 8B 4B 38 0F B7 D5 48 8B 89 E0 0C 00 00 E8 ?? ?? ?? ?? 0F BA E0 19", "EnemyReflects", address =>
        {
            _battle = (nint*)Utils.GetGlobalAddress(address + 0x2C);
            _unitGone = hooks.CreateWrapper<UnitCheckDelegate>(Utils.GetCallTarget(address + 0x71), out _);
            _unitHasStatus = hooks.CreateWrapper<UnitCheckDelegate>(Utils.GetCallTarget(address + 0x86), out _);
            _enemyReflectsHook = hooks.CreateHook<EnemyConditionDelegate>(EnemyReflects, address).Activate();
        });

        Utils.SigScan("48 89 5C 24 10 48 89 6C 24 18 48 89 74 24 20 57 41 54 41 55 41 56 41 57 48 81 EC 30 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 F8 00 00 00 48 8B E9", "ResolveAction", address =>
        {
            _skillDamageType = hooks.CreateWrapper<SkillDamageTypeDelegate>(Utils.GetCallTarget(address + 0xFB), out _);
            _resolveActionHook = hooks.CreateHook<ResolveActionDelegate>(ResolveAction, address).Activate();
        });

        Utils.SigScan("40 57 41 57 48 81 EC 98 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 D0 00 00 00", "AnalysisScreen", address =>
        {
            _renderSpriteHook = hooks.CreateHook<RenderUISpriteDelegate>(RenderUISprite, Utils.GetCallTarget(address + 0x1E5)).Activate();
            _analysisScreenHook = hooks.CreateHook<AnalysisScreenDelegate>(AnalysisScreen, address).Activate();
        });

        Utils.SigScan("40 57 48 83 EC 30 48 8B F9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? B9 00 08 00 00 E8 ?? ?? ?? ?? 85 C0 0F 85 ?? ?? ?? ?? 8B 87 20 05 00 00", "AnalyzeCommand", address =>
        {
            _analyzeCommandHook = hooks.CreateHook<AnalyzeCommandDelegate>(AnalyzeCommand, address).Activate();
        });

        Utils.SigScan("48 8B 86 E0 0C 00 00 0F B7 48 02 E8 ?? ?? ?? ?? 48 8B 0D ?? ?? ?? ?? 48 8B D3 48 8B 89 F0 14 00 00 E8", "AnalyzeCommandComplete", address =>
        {
            // The native callee starts with a protected jump. Replace only this call in AnalyzeCommand.
            nint callSite = address + 11;
            _completeAnalysis = hooks.CreateWrapper<CompleteAnalysisDelegate>(Utils.GetCallTarget(callSite), out _);
            string call = hooks.Utilities.GetAbsoluteCallMnemonics<CompleteAnalysisDelegate>(OnCompleteAnalysis, out var wrapper);
            _completionWrapper = wrapper;
            // Reloaded needs more than the call's 5 bytes, so the next rip-relative mov is covered and redone here
            nint global = callSite + 12 + *(int*)(callSite + 8);
            _completionHook = hooks.CreateAsmHook(["use64", call, $"mov rcx, {global}", "mov rcx, [rcx]"], callSite, AsmHookBehaviour.DoNotExecuteOriginal, 12).Activate();
            Utils.Log("Native analysis completion call redirected.");
        });
    }

    private bool CanOpenQuickPanel => _completionHook != null && _analysisScreenHook != null && _renderSpriteHook != null &&
        _analyzed != null && _known != null && _screenElements != null && _unitTbl != 0;


    private bool IsAnalyzed(ushort enemy) => _analyzed != null && enemy < AnalyzedBits && (_analyzed[enemy >> 5] & (1u << (enemy & 31))) != 0;

    private bool IsKnown(ushort enemy, int element)
    {
        int bit = enemy * Elements + element;
        return _known != null && (uint)element < Elements && bit < KnownBits && (_known[bit >> 5] & (1u << (bit & 31))) != 0;
    }

    private void SetKnown(ushort enemy, int element)
    {
        int bit = enemy * Elements + element;
        if (_known != null && (uint)element < Elements && bit < KnownBits)
        {
            _known[bit >> 5] |= 1u << (bit & 31);
        }
    }

    private bool IsScreenElement(int element)
    {
        for (int slot = 0; slot < ScreenElements; slot++)
        {
            if (_screenElements[slot] == element)
            {
                return true;
            }
        }

        return false;
    }

    private bool AllAffinitiesKnown(ushort enemy)
    {
        for (int slot = 0; slot < ScreenElements; slot++)
        {
            if (!IsKnown(enemy, _screenElements[slot]))
            {
                return false;
            }
        }

        return true;
    }

    private bool TryGetScanFlags(ushort enemy, out byte* scan)
    {
        nint table = _unitTbl != 0 ? *(nint*)_unitTbl : 0;
        scan = table != 0 ? (byte*)(table + enemy * EnemyStatsSize + EnemyStatsScan) : null;
        if (scan != null && !IsReadable((nint)scan, 1))
        {
            scan = null;
        }

        return scan != null;
    }

    private static bool IsReadable(nint address, int size)
    {
        if (address < 0x10000 || address > 0x7FFF_FFFE_FFFF)
        {
            return false;
        }

        if (VirtualQuery(address, out var info, (nuint)sizeof(MemoryBasicInformation)) == 0)
        {
            return false;
        }

        const uint Commit = 0x1000, NoAccess = 0x01, Guard = 0x100;
        return info.State == Commit && (info.Protect & (NoAccess | Guard)) == 0 && info.Protect != 0
            && address + size <= info.BaseAddress + info.RegionSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryBasicInformation
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll")]
    private static extern nuint VirtualQuery(nint address, out MemoryBasicInformation info, nuint length);


    private void ResolveAction(nint action)
    {
        _resolveActionHook!.OriginalFunction(action);
        try
        {
            RecordAction(action);
        }
        catch (Exception ex)
        {
            Utils.LogError("Could not record the action's results", ex);
        }
    }

    private void RecordAction(nint action)
    {
        if (_known == null || _screenElements == null || _skillDamageType == null || _applyAffinity == null || *(int*)(action + ActionFailed) == 1)
        {
            return;
        }

        nint attacker = *(nint*)(action + ActionModel);
        if (attacker == 0 || *(byte*)(attacker + ModelSide) != 0)
        {
            return;
        }

        ushort skill = *(ushort*)(action + ActionSkill);
        short element = _skillDamageType(*(nint*)(attacker + ModelInfo), skill);
        bool affinityAttack = element >= 0 && element < Elements && IsScreenElement(element);

        int targets = Math.Min((int)*(ushort*)(action + ActionTargetCount), MaxTargets);
        for (int i = 0; i < targets; i++)
        {
            nint unit = *(nint*)(action + ActionTargets + i * 8);
            nint model = unit != 0 ? *(nint*)(unit + UnitModel) : 0;
            if (model == 0 || *(byte*)(model + ModelSide) != 1)
            {
                continue;
            }

            ushort enemy = *(ushort*)(model + ModelEnemy);
            nint info = *(nint*)(model + ModelInfo);
            bool reflected = *(int*)(unit + UnitReflected) == 1;
            ushort result = *(ushort*)(unit + UnitResult);

            if (affinityAttack && !IsKnown(enemy, element) && WasAffinityTested(info, element, result, reflected))
            {
                SetKnown(enemy, element);
                if (_configuration.LogDiscoveries)
                {
                    Utils.Log($"Enemy {enemy}: {ElementNames[element]} affinity discovered (skill {skill}).");
                }
            }

            // The game marks the killing blow itself while resolving the action
            if (!reflected && !_defeated.Contains(enemy))
            {
                bool kills = *(int*)(unit + UnitDies) == 1;
                int hits = *(byte*)(unit + UnitHitCount);
                for (int hit = 0; hit < hits && !kills; hit++)
                {
                    kills = (*(ushort*)(unit + UnitHitFlags + hit * UnitHitSize) & HitKills) != 0;
                }

                if (kills)
                {
                    _defeated.Add(enemy);
                    if (_configuration.LogDiscoveries)
                    {
                        Utils.Log($"Enemy {enemy}: defeated; level, HP, SP and skills are now shown.");
                    }
                }
            }

            CompleteIfMastered(enemy);
        }
    }

    private bool WasAffinityTested(nint info, short element, ushort result, bool reflected)
    {
        if (!reflected && result == ResultHit)
        {
            return true;
        }

        uint affinity = _applyAffinity!(info, element);
        if (reflected)
        {
            return (affinity & AffinityRepel) != 0;
        }

        return (result == ResultNull && (affinity & AffinityNull) != 0) || (result == ResultDrain && (affinity & AffinityDrain) != 0);
    }

    private void CompleteIfMastered(ushort enemy)
    {
        if (_completeAnalysis == null || IsAnalyzed(enemy) || !_defeated.Contains(enemy) || !AllAffinitiesKnown(enemy) || _completionRefused.Contains(enemy))
        {
            return;
        }

        _completeAnalysis(enemy);
        if (IsAnalyzed(enemy))
        {
            if (_configuration.LogDiscoveries)
            {
                Utils.Log($"Enemy {enemy}: every affinity discovered and defeated; now fully analyzed.");
            }
        }
        else
        {
            _completionRefused.Add(enemy);
            Utils.LogError($"The game's analysis completion did not mark enemy {enemy}; left as partly known.");
        }
    }


    private int EnemyReflects(nint unit, ushort element)
    {
        nint model = *(nint*)(unit + 0x38);
        if (*(byte*)(model + ModelSide) != 0 || _applyAffinity == null || *_battle == 0)
            return _enemyReflectsHook!.OriginalFunction(unit, element);

        for (nint other = *(nint*)(*_battle + 0x1B0); other != 0; other = *(nint*)(other + 0x570))
        {
            nint enemyModel = *(nint*)(other + 0x38);
            if ((*(byte*)(other + 0x1E) & 9) != 9 || *(byte*)(enemyModel + ModelSide) != 1)
                continue;

            nint info = *(nint*)(enemyModel + ModelInfo);
            if (_unitGone!(info, 0) != 0 || _unitHasStatus!(info, 0x80000) != 0)
                continue;

            ushort enemy = *(ushort*)(enemyModel + ModelEnemy);
            if ((IsAnalyzed(enemy) || IsKnown(enemy, element)) && (_applyAffinity(info, (short)element) & AffinityRepel) != 0)
                return 1;
        }
        return 0;
    }

    private void OnCompleteAnalysis(ushort enemy)
    {
        if (_openingQuickPanel && !IsAnalyzed(enemy))
        {
            _panelEnemy = enemy;
            _panelProgressive = true;
            return;
        }
        _completeAnalysis!(enemy);
    }

    private void AnalyzeCommand(nint action)
    {
        int step = *(int*)(action + ActionStep);
        if (step == 1)
        {
            _quickAction = CanOpenQuickPanel && IsQuickAnalyze() ? action : 0;
            _panelProgressive = false;
        }

        bool quick = action == _quickAction;
        // Uses the game's own hidden-affinities flag so the navigator comment gives nothing away
        byte* scan = null;
        byte saved = 0;
        if (quick && _panelProgressive && step == 2 && !IsAnalyzed(_panelEnemy) && TryGetScanFlags(_panelEnemy, out scan))
        {
            saved = *scan;
            *scan |= HideAffinities;
        }

        ushort* flags = (ushort*)(action + ActionFlags);
        ushort inserted = (ushort)(*flags & InsertedAction);
        bool opening = quick && step == 1;
        bool closing = quick && step == 6;
        if (opening)
            *flags |= InsertedAction; // Bypass the native check that normally only permits a finished scan.
        if (closing)
            *flags &= unchecked((ushort)~InsertedAction); // Preserve the active turn, including during Shift.

        bool previous = _openingQuickPanel;
        _openingQuickPanel = opening;
        try
        {
            _analyzeCommandHook!.OriginalFunction(action);
        }
        finally
        {
            _openingQuickPanel = previous;
            if (opening || closing)
                *flags = (ushort)((*flags & ~InsertedAction) | inserted);
            if (closing)
                _quickAction = 0;
            if (scan != null)
                *scan = saved;
        }
    }

    private ulong BattleMenu(nint menu, nint battle, nint arg)
    {
        _battleInfo = battle;
        return _battleMenuHook!.OriginalFunction(menu, battle, arg);
    }

    // The command menu clears this every time it runs and sets it only for the quick Analyze button
    private bool IsQuickAnalyze()
    {
        nint battle = _battleInfo;
        return battle != 0 && IsReadable(battle + QuickAnalyze, 4) && *(int*)(battle + QuickAnalyze) == 1;
    }

    private void AnalysisScreen(nint context, nint screen, nint unused, nint text)
    {
        // A bad read here crashes the game, so every pointer is checked first
        nint model = 0;
        ushort enemy = 0;
        byte* scan = null;
        if (IsReadable(screen, ScreenUnit + 8) && (*(byte*)screen & 1) != 0)
        {
            nint unit = *(nint*)(screen + ScreenUnit);
            model = IsReadable(unit, UnitModel + 8) ? *(nint*)(unit + UnitModel) : 0;
            if (IsReadable(model, ModelEnemy + 2))
            {
                enemy = *(ushort*)(model + ModelEnemy);
                TryGetScanFlags(enemy, out scan);
            }
            else
            {
                model = 0;
            }
        }

        if (model == 0 || scan == null || IsAnalyzed(enemy))
        {
            _analysisScreenHook!.OriginalFunction(context, screen, unused, text);
            return;
        }

        // General data shows once the enemy has been defeated, affinities one at a time
        byte saved = *scan;
        *scan = (byte)((saved & ~(HideGeneral | HideAffinities)) | (_defeated.Contains(enemy) ? 0 : HideGeneral));
        _filterEnemy = enemy;
        _slotStage = 0;
        _filtering = true;
        try
        {
            _analysisScreenHook!.OriginalFunction(context, screen, unused, text);
        }
        finally
        {
            _filtering = false;
            *scan = saved;
        }
    }

    private void RenderUISprite(nint context, int atlas, int sprite, float x, float y, byte r, byte g, byte b, byte a)
    {
        if (_filtering && atlas == Atlas && _screenElements != null)
        {
            if (sprite == SlotFrameLeft)
            {
                _slotStage = 1;
            }
            else if (sprite == SlotFrameRight && _slotStage == 1)
            {
                _slotStage = 2;
            }
            else if (_slotStage == 2 && sprite >= FirstElementIcon && sprite <= LastElementIcon)
            {
                _slotStage = 3;
                _slotKnown = IsKnown(_filterEnemy, _screenElements[sprite - FirstElementIcon]);
                if (!_slotKnown)
                {
                    r = (byte)(r * 2 / 5);
                    g = (byte)(g * 2 / 5);
                    b = (byte)(b * 2 / 5);
                }
            }
            else if (_slotStage == 3 && sprite >= FirstAffinityMark && sprite <= LastAffinityMark)
            {
                _slotStage = 0;
                if (!_slotKnown)
                {
                    return;
                }
            }
            else
            {
                _slotStage = 0;
            }
        }

        _renderSpriteHook!.OriginalFunction(context, atlas, sprite, x, y, r, g, b, a);
    }


    private void LoadSaveChunk(nint context, uint chunk, uint size, nint data)
    {
        _loadSaveChunkHook!.OriginalFunction(context, chunk, size, data);
        if (chunk == KnownAffinitiesSaveChunk)
        {
            ClearSession("a save was loaded");
        }
    }

    private void ResetKnownAffinities()
    {
        _resetKnownHook!.OriginalFunction();
        ClearSession("a new game started");
    }

    private void ClearSession(string reason)
    {
        _defeated.Clear();
        _completionRefused.Clear();
        _panelProgressive = false;
        _quickAction = 0;
        Utils.LogDebug($"Session knowledge cleared: {reason}.");
    }

    public override void ConfigurationUpdated(Config configuration)
    {
        _configuration = configuration;
        Utils.UpdateConfig(configuration);
    }

    [Function(CallingConventions.Microsoft)]
    private delegate void ResolveActionDelegate(nint action);

    [Function(CallingConventions.Microsoft)]
    private delegate void AnalyzeCommandDelegate(nint action);

    [Function(CallingConventions.Microsoft)]
    private delegate void CompleteAnalysisDelegate(ushort enemy);

    [Function(CallingConventions.Microsoft)]
    private delegate void AnalysisScreenDelegate(nint context, nint screen, nint unused, nint text);

    [Function(CallingConventions.Microsoft)]
    private delegate void RenderUISpriteDelegate(nint context, int atlas, int sprite, float x, float y, byte r, byte g, byte b, byte a);

    [Function(CallingConventions.Microsoft)]
    private delegate void LoadSaveChunkDelegate(nint context, uint chunk, uint size, nint data);

    [Function(CallingConventions.Microsoft)]
    private delegate void ResetKnownAffinitiesDelegate();

    [Function(CallingConventions.Microsoft)]
    private delegate ulong BattleMenuDelegate(nint menu, nint battle, nint arg);

    [Function(CallingConventions.Microsoft)]
    private delegate short SkillDamageTypeDelegate(nint info, ushort skill);

    [Function(CallingConventions.Microsoft)]
    private delegate uint ApplyAffinityDelegate(nint info, short damageType);

    [Function(CallingConventions.Microsoft)]
    private delegate int EnemyConditionDelegate(nint unit, ushort element);

    [Function(CallingConventions.Microsoft)]
    private delegate int UnitCheckDelegate(nint info, int value);

#pragma warning disable CS8618
    public Mod() { }
#pragma warning restore CS8618
}
