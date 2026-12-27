# Progressive Analyze

Progressive Analyze changes P3P's Analyze screen so elemental/physical affinity information is learned by actually testing attacks instead of being revealed all at once.

## Behavior

- Analyze still shows the enemy's normal basic information such as HP and SP.
- All nine affinity slots begin hidden.
- Using a damage type against an enemy permanently reveals that affinity slot for that enemy type.
- Neutral results show the normal element icon without a modifier badge.
- Weak, Resist, Null, Repel, and Absorb continue to use P3P's native result graphics once that damage type has been discovered.

## Safe persistence

Discovery data is never written into Persona 3 Portable's save structure.

The mod detects the save slot P3P successfully loads and stores its own sidecar file in:

`p3ppc.progressiveAnalyze/SaveData/slot_XX.json`

Each slot gets its own JSON. When P3P successfully saves into another slot, the current Analyze knowledge is copied to that slot as well, matching Save As behavior.

The JSON is written atomically through a temporary file and flushed before replacement. Disabling or removing the mod does not alter P3P save files. Re-enabling it restores the sidecar knowledge as long as the mod's `SaveData` folder is still present.

## Native hooks used

The slot tracking follows P3P's real memcard path rather than guessing from gameplay state:

- save panel operation thunk near `0x140271D00`
- load-slot thunk near `0x14032F860`
- save-slot writer `FUN_14032F950`

The load hook is only accepted after the save panel selected that same slot and the native load function reports success. This prevents background save-slot enumeration from changing Progressive Analyze's active sidecar.
