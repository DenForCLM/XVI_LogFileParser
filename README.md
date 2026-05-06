# XVI_LogFileParser

Replacement LogParser.dll for the XVI log analysis tool — adds support for new XVI 5.0.6 log format with timezone offset and extracts log level as a separate column.


-----------------------------------------------
XVI Log File Parser — User Guide
-----------------------------------------------
What it does
Reads XVI system log files from a selected folder, merges and sorts them by timestamp across all sources, and exports the result to Excel with colour-coded rows for key events.

Installation / Update

Close LogFileParser.exe if it is open.
Copy LogParser.dll into the same folder as LogFileParser.exe, replacing the existing file.
That is the only file you need to replace.


How to use

Launch LogFileParser.exe.
- Select a log folder — click Browse and navigate to the folder that contains the .log files for the session you want to analyse. The tool scans that folder automatically.
- Choose sources — the left panel lists all recognised log sources (Gantry, MVDCB, KVGenerator, etc.). 
- Filter by date (optional) — if the folder contains logs spanning multiple days, you can enter a specific date to limit the output to that day only.
- Click Parse — the tool reads all selected log files, merges the entries in chronological order and opens the result in Excel.



Row colours in Excel
ColourTrigger keyword in the message
Light blue - xray
Yellow - volume
Light green - Completion Code 0x8
Hot pink - Standby or SafeWait
Orange - preparatory
Blue highlight - New Session — marks the start of a new application session
