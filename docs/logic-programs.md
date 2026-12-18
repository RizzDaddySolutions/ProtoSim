# Logic programs, instances and files

## Programs are templates

A logic program is a function block diagram that declares **parameters**. Block settings refer to a parameter as
`{Name}`:

- a Tag in or Tag out block's tag: `{Level}`, or part of one: `{Unit}/Level`
- a number: a Hysteresis block's On of `{Low}`, a timer's PT of `{Delay}`
- write `{{` and `}}` for literal braces

Parameter types are **Tag**, **Number**, **Bool** and **Text**. A parameter can have a default; an instance that
leaves it empty uses the default. A parameter with no default must be filled in by every instance that uses it.

An **instance** runs a program with its own values and its own block state (timers, counters, latches, PID
integrators). Twenty pumps on twenty tanks is one program and twenty instance rows. A program with no instances
doesn't run. Unticking a program's *Enabled* stops all of its instances.

A parameter's value (or default) can use other parameters too. With 20 levels named `TANK1.LEVEL` to
`TANK20.LEVEL`, give the program a Number parameter *Tank Number* and a Tag parameter *Level* with the default
`TANK{Tank Number}.LEVEL`; an instance with Tank Number 14 reads `TANK14.LEVEL`. A tag can be referred to by its bare
name when no other device has a tag with that name; otherwise use `Device/Tag`.

In the designer, the **Parameters** tab under the canvas lists the selected program's parameters, and the
**Instances** tab lists its instances, one row each with a summary of the values it sets. A green dot means every
value is valid and every tag it uses exists; a red dot means something doesn't bind (hover for why). **Values…**
(or double-clicking a row) opens the instance's values as a table, one row per parameter, with a filter, an
*Only problems* switch, what each value resolves to, and arrows to step through the instances. The magnifier
beside a Tag value opens a filterable list of the project's tags. Programs are named when added and renamed with
the pencil button. **Options > Show blocks and tags panel** hides the left column; **Panels** hides single panels. While running, **Live** picks the instance whose values the canvas shows. Renaming a parameter
updates the blocks that use it. Double-click a block to open its edit form; hover over a tag block to see the full tag name.
While running, the canvas shows the selected instance's substituted parameter values (rather than `{Name}` placeholders).
Drag a block's lower-right corner to resize it; the size is saved with the program and preserved in JSON and program CSV exports.

![Instances of a pump program; Tank 21 doesn't bind](screenshots/logic-instances.png)

![An instance's values, with what they resolve to](screenshots/logic-instance-values.png)

## Fixed scan rate

The engine runs at one fixed scan interval for the whole project (**Scan** in the designer toolbar, default
100 ms). Every scan runs every enabled instance once, in order, with a time step equal to the scan interval, so
timers, integrators and PID loops behave the same however busy the computer is. Scans are scheduled on an absolute
timeline, so the rate doesn't drift. A scan that takes longer than the interval is counted as an **overrun** (shown
in the status) and the next scan starts straight away.

Projects from before this change open with one instance per program and the fastest of the old per-program scan
intervals.

## Files

**Programs > Import programs or instances (CSV/JSON)…** reads any of the three formats below. A program with the same name as
an existing one replaces it, and the existing instances run the new version. An instance with the same name as an
existing one is updated. Unknown parameters and programs are reported. JSON packages contain both programs and instances;
CSV exports programs and instances as separate files. The **Programs** menu can export the selected or all programs and instances.

### JSON

```json
{
  "format": "protosim-logic",
  "version": 1,
  "programs": [
    {
      "name": "Pump control",
      "description": "Starts the pump at Low, stops it at High",
      "parameters": [
        { "name": "Level", "kind": "Tag" },
        { "name": "Pump", "kind": "Tag" },
        { "name": "Low", "kind": "Number", "default": "20" },
        { "name": "High", "kind": "Number", "default": "80" }
      ],
      "blocks": [
        { "id": "level", "type": "TAG_IN", "x": 60, "y": 80, "params": { "Tag": "{Level}" } },
        { "id": "band", "type": "HYST", "x": 300, "y": 80, "label": "Fill band", "params": { "On": "{Low}", "Off": "{High}" } },
        { "id": "pump", "type": "TAG_OUT", "x": 540, "y": 80, "params": { "Tag": "{Pump}" } }
      ],
      "wires": [
        { "fromBlock": "level", "fromPort": "Value", "toBlock": "band", "toPort": "In" },
        { "fromBlock": "band", "fromPort": "Q", "toBlock": "pump", "toPort": "In" }
      ]
    }
  ],
  "instances": [
    { "name": "Tank 1", "program": "Pump control", "arguments": { "Level": "Tank 1/Level", "Pump": "Tank 1/Pump run" } },
    { "name": "Tank 2", "program": "Pump control", "arguments": { "Level": "Tank 2/Level", "Pump": "Tank 2/Pump run", "Low": "30" } }
  ]
}
```

A single program object, or an array of programs, is accepted too. Block ids only need to be unique within their
program. Block types and port names are the ones in the designer's palette (the block's tooltip lists its ports).

### Program CSV

One row per record; the first header must be `Record`. Rows can be in any order, and lines starting with `#` are
ignored.

| Record | Program | Item | Type | Value | X | Y | Width | Height | Description |
|---|---|---|---|---|---|---|---|---|---|
| `Program` | name | | | enabled (`true`/`false`) | | | | | description |
| `Parameter` | program | parameter name | `Tag`, `Number`, `Bool` or `Text` | default | | | | | description |
| `Block` | program | block id | block type, e.g. `TON` | label | x | y | width | height | |
| `Setting` | program | block id | setting name, e.g. `PT` | value | | | | | |
| `Wire` | program | from `block.port` | | to `block.port` | | | | | |

```csv
Record,Program,Item,Type,Value,X,Y,Width,Height,Description
Parameter,Pump control,Level,Tag,,,,,,
Parameter,Pump control,Pump,Tag,,,,,,
Parameter,Pump control,Low,Number,20,,,,,
Parameter,Pump control,High,Number,80,,,,,
Block,Pump control,level,TAG_IN,,60,80,176,74,
Setting,Pump control,level,Tag,{Level}
Block,Pump control,band,HYST,Fill band,300,80,220,74,
Setting,Pump control,band,On,{Low}
Setting,Pump control,band,Off,{High}
Block,Pump control,pump,TAG_OUT,,540,80,176,74,
Setting,Pump control,pump,Tag,{Pump}
Wire,Pump control,level.Value,,band.In
Wire,Pump control,band.Q,,pump.In
```

### Instance CSV

One row per instance, one column per parameter; the first header must be `Instance`. An empty cell uses the
parameter's default. This is the easiest way to set up many identical pieces of equipment in a spreadsheet.

```csv
Instance,Program,Enabled,Level,Pump,Low,High
Tank 1,Pump control,true,Tank 1/Level,Tank 1/Pump run,,
Tank 2,Pump control,true,Tank 2/Level,Tank 2/Pump run,30,
Tank 3,Pump control,false,Tank 3/Level,Tank 3/Pump run,,90
```

## Server API

The headless server has the same import and export (see [headless.md](headless.md)):

```bash
curl -k -H "Authorization: Bearer $TOKEN" "https://server:5880/api/logic/export?format=instances-csv" -o instances.csv
curl -k -H "Authorization: Bearer $TOKEN" --data-binary @instances.csv https://server:5880/api/logic/import
curl -k -H "Authorization: Bearer $TOKEN" -X PUT -H "Content-Type: application/json" -d '{"scanMs":50}' https://server:5880/api/logic/scan-rate
```
