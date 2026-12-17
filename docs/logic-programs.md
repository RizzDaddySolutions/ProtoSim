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

In the designer, the **Parameters** and **Instances** tabs under the canvas edit the selected program's parameters
and instances. While running, **Live** picks the instance whose values the canvas shows. Renaming a parameter
updates the blocks that use it.

![Logic designer with a pump program run by four tank instances](screenshots/logic-instances.png)

## Fixed scan rate

The engine runs at one fixed scan interval for the whole project (**Scan** in the designer toolbar, default
100 ms). Every scan runs every enabled instance once, in order, with a time step equal to the scan interval, so
timers, integrators and PID loops behave the same however busy the computer is. Scans are scheduled on an absolute
timeline, so the rate doesn't drift. A scan that takes longer than the interval is counted as an **overrun** (shown
in the status) and the next scan starts straight away.

Projects from before this change open with one instance per program and the fastest of the old per-program scan
intervals.

## Files

**Programs > Import programs or instances…** reads any of the three formats below. A program with the same name as
an existing one replaces it, and the existing instances run the new version. An instance with the same name as an
existing one is updated. Unknown parameters and programs are reported.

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

| Record | Program | Item | Type | Value | X | Y | Description |
|---|---|---|---|---|---|---|---|
| `Program` | name | | | enabled (`true`/`false`) | | | description |
| `Parameter` | program | parameter name | `Tag`, `Number`, `Bool` or `Text` | default | | | description |
| `Block` | program | block id | block type, e.g. `TON` | label | x | y | |
| `Setting` | program | block id | setting name, e.g. `PT` | value | | | |
| `Wire` | program | from `block.port` | | to `block.port` | | | |

```csv
Record,Program,Item,Type,Value,X,Y,Description
Parameter,Pump control,Level,Tag,,,,
Parameter,Pump control,Pump,Tag,,,,
Parameter,Pump control,Low,Number,20,,,
Parameter,Pump control,High,Number,80,,,
Block,Pump control,level,TAG_IN,,60,80,
Setting,Pump control,level,Tag,{Level}
Block,Pump control,band,HYST,Fill band,300,80,
Setting,Pump control,band,On,{Low}
Setting,Pump control,band,Off,{High}
Block,Pump control,pump,TAG_OUT,,540,80,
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
