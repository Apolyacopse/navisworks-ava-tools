using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace AvaTools.CategoryParameterExport.Core
{
    /// <summary>
    /// Element > Category (Revit category names as Navisworks shows them) -> IFC entity and predefined type. Defaults below; a user file
    /// (one "Category = IfcClass" per line, '#' comments) overrides or adds lines. Only the classes in
    /// <see cref="Supported"/> can be written (their attributes are known); anything else falls back to
    /// IfcBuildingElementProxy and is reported.
    /// </summary>
    public sealed class IfcClassMap
    {
        public const string Proxy = "IfcBuildingElementProxy";
        /// <summary>Mapping value that leaves a category out of the export (rooms, areas, analytical lines...).</summary>
        public const string Skip = "Skip";

        /// <summary>IFC classes the writer supports -> their predefined types (from the IFC4 schema; all of them are valid in IFC4.3 too).</summary>
        public static readonly Dictionary<string, string> Supported = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "IfcActuator", "ELECTRICACTUATOR HANDOPERATEDACTUATOR HYDRAULICACTUATOR PNEUMATICACTUATOR THERMOSTATICACTUATOR" },
            { "IfcAirTerminal", "DIFFUSER GRILLE LOUVRE REGISTER" },
            { "IfcAirToAirHeatRecovery", "FIXEDPLATECOUNTERFLOWEXCHANGER FIXEDPLATECROSSFLOWEXCHANGER FIXEDPLATEPARALLELFLOWEXCHANGER ROTARYWHEEL RUNAROUNDCOILLOOP HEATPIPE TWINTOWERENTHALPYRECOVERYLOOPS THERMOSIPHONSEALEDTUBEHEATEXCHANGERS THERMOSIPHONCOILTYPEHEATEXCHANGERS" },
            { "IfcAlarm", "BELL BREAKGLASSBUTTON LIGHT MANUALPULLBOX SIREN WHISTLE" },
            { "IfcAudioVisualAppliance", "AMPLIFIER CAMERA DISPLAY MICROPHONE PLAYER PROJECTOR RECEIVER SPEAKER SWITCHER TELEPHONE TUNER" },
            { "IfcBeam", "BEAM JOIST HOLLOWCORE LINTEL SPANDREL T_BEAM" },
            { "IfcBoiler", "WATER STEAM" },
            { "IfcBuildingElementProxy", "COMPLEX ELEMENT PARTIAL PROVISIONFORVOID PROVISIONFORSPACE" },
            { "IfcCableCarrierFitting", "BEND CROSS REDUCER TEE" },
            { "IfcCableCarrierSegment", "CABLELADDERSEGMENT CABLETRAYSEGMENT CABLETRUNKINGSEGMENT CONDUITSEGMENT" },
            { "IfcCableFitting", "CONNECTOR ENTRY EXIT JUNCTION TRANSITION" },
            { "IfcCableSegment", "BUSBARSEGMENT CABLESEGMENT CONDUCTORSEGMENT CORESEGMENT" },
            { "IfcChiller", "AIRCOOLED WATERCOOLED HEATRECOVERY" },
            { "IfcCoil", "DXCOOLINGCOIL ELECTRICHEATINGCOIL GASHEATINGCOIL HYDRONICCOIL STEAMHEATINGCOIL WATERCOOLINGCOIL WATERHEATINGCOIL" },
            { "IfcColumn", "COLUMN PILASTER" },
            { "IfcCommunicationsAppliance", "ANTENNA COMPUTER FAX GATEWAY MODEM NETWORKAPPLIANCE NETWORKBRIDGE NETWORKHUB PRINTER REPEATER ROUTER SCANNER" },
            { "IfcCompressor", "DYNAMIC RECIPROCATING ROTARY SCROLL TROCHOIDAL SINGLESTAGE BOOSTER OPENTYPE HERMETIC SEMIHERMETIC WELDEDSHELLHERMETIC ROLLINGPISTON ROTARYVANE SINGLESCREW TWINSCREW" },
            { "IfcController", "FLOATING PROGRAMMABLE PROPORTIONAL MULTIPOSITION TWOPOSITION" },
            { "IfcCoolingTower", "NATURALDRAFT MECHANICALINDUCEDDRAFT MECHANICALFORCEDDRAFT" },
            { "IfcCovering", "CEILING FLOORING CLADDING ROOFING MOLDING SKIRTINGBOARD INSULATION MEMBRANE SLEEVING WRAPPING" },
            { "IfcCurtainWall", "" },
            { "IfcDamper", "BACKDRAFTDAMPER BALANCINGDAMPER BLASTDAMPER CONTROLDAMPER FIREDAMPER FIRESMOKEDAMPER FUMEHOODEXHAUST GRAVITYDAMPER GRAVITYRELIEFDAMPER RELIEFDAMPER SMOKEDAMPER" },
            { "IfcDiscreteAccessory", "ANCHORPLATE BRACKET SHOE" },
            { "IfcDoor", "DOOR GATE TRAPDOOR" },
            { "IfcDuctFitting", "BEND CONNECTOR ENTRY EXIT JUNCTION OBSTRUCTION TRANSITION" },
            { "IfcDuctSegment", "RIGIDSEGMENT FLEXIBLESEGMENT" },
            { "IfcDuctSilencer", "FLATOVAL RECTANGULAR ROUND" },
            { "IfcElectricAppliance", "DISHWASHER ELECTRICCOOKER FREESTANDINGELECTRICHEATER FREESTANDINGFAN FREESTANDINGWATERHEATER FREESTANDINGWATERCOOLER FREEZER FRIDGE_FREEZER HANDDRYER KITCHENMACHINE MICROWAVE PHOTOCOPIER REFRIGERATOR TUMBLEDRYER VENDINGMACHINE WASHINGMACHINE" },
            { "IfcElectricDistributionBoard", "CONSUMERUNIT DISTRIBUTIONBOARD MOTORCONTROLCENTRE SWITCHBOARD" },
            { "IfcElectricFlowStorageDevice", "BATTERY CAPACITORBANK HARMONICFILTER INDUCTORBANK UPS" },
            { "IfcElectricGenerator", "CHP ENGINEGENERATOR STANDALONE" },
            { "IfcElectricMotor", "DC INDUCTION POLYPHASE RELUCTANCESYNCHRONOUS SYNCHRONOUS" },
            { "IfcFan", "CENTRIFUGALFORWARDCURVED CENTRIFUGALRADIAL CENTRIFUGALBACKWARDINCLINEDCURVED CENTRIFUGALAIRFOIL TUBEAXIAL VANEAXIAL PROPELLORAXIAL" },
            { "IfcFilter", "AIRPARTICLEFILTER COMPRESSEDAIRFILTER ODORFILTER OILFILTER STRAINER WATERFILTER" },
            { "IfcFireSuppressionTerminal", "BREECHINGINLET FIREHYDRANT HOSEREEL SPRINKLER SPRINKLERDEFLECTOR" },
            { "IfcFlowMeter", "ENERGYMETER GASMETER OILMETER WATERMETER" },
            { "IfcFooting", "CAISSON_FOUNDATION FOOTING_BEAM PAD_FOOTING PILE_CAP STRIP_FOOTING" },
            { "IfcFurniture", "CHAIR TABLE DESK BED FILECABINET SHELF SOFA" },
            { "IfcHeatExchanger", "PLATE SHELLANDTUBE" },
            { "IfcInterceptor", "CYCLONIC GREASE OIL PETROL" },
            { "IfcJunctionBox", "DATA POWER" },
            { "IfcLamp", "COMPACTFLUORESCENT FLUORESCENT HALOGEN HIGHPRESSUREMERCURY HIGHPRESSURESODIUM LED METALHALIDE OLED TUNGSTENFILAMENT" },
            { "IfcLightFixture", "POINTSOURCE DIRECTIONSOURCE SECURITYLIGHTING" },
            { "IfcMechanicalFastener", "ANCHORBOLT BOLT DOWEL NAIL NAILPLATE RIVET SCREW SHEARCONNECTOR STAPLE STUDSHEARCONNECTOR" },
            { "IfcMedicalDevice", "AIRSTATION FEEDAIRUNIT OXYGENGENERATOR OXYGENPLANT VACUUMSTATION" },
            { "IfcMember", "BRACE CHORD COLLAR MEMBER MULLION PLATE POST PURLIN RAFTER STRINGER STRUT STUD" },
            { "IfcOutlet", "AUDIOVISUALOUTLET COMMUNICATIONSOUTLET POWEROUTLET DATAOUTLET TELEPHONEOUTLET" },
            { "IfcPile", "BORED DRIVEN JETGROUTING COHESION FRICTION SUPPORT" },
            { "IfcPipeFitting", "BEND CONNECTOR ENTRY EXIT JUNCTION OBSTRUCTION TRANSITION" },
            { "IfcPipeSegment", "CULVERT FLEXIBLESEGMENT RIGIDSEGMENT GUTTER SPOOL" },
            { "IfcPlate", "CURTAIN_PANEL SHEET" },
            { "IfcProtectiveDevice", "CIRCUITBREAKER EARTHLEAKAGECIRCUITBREAKER EARTHINGSWITCH FUSEDISCONNECTOR RESIDUALCURRENTCIRCUITBREAKER RESIDUALCURRENTSWITCH VARISTOR" },
            { "IfcPump", "CIRCULATOR ENDSUCTION SPLITCASE SUBMERSIBLEPUMP SUMPPUMP VERTICALINLINE VERTICALTURBINE" },
            { "IfcRailing", "HANDRAIL GUARDRAIL BALUSTRADE" },
            { "IfcRamp", "STRAIGHT_RUN_RAMP TWO_STRAIGHT_RUN_RAMP QUARTER_TURN_RAMP TWO_QUARTER_TURN_RAMP HALF_TURN_RAMP SPIRAL_RAMP" },
            { "IfcRoof", "FLAT_ROOF SHED_ROOF GABLE_ROOF HIP_ROOF HIPPED_GABLE_ROOF GAMBREL_ROOF MANSARD_ROOF BARREL_ROOF RAINBOW_ROOF BUTTERFLY_ROOF PAVILION_ROOF DOME_ROOF FREEFORM" },
            { "IfcSanitaryTerminal", "BATH BIDET CISTERN SHOWER SINK SANITARYFOUNTAIN TOILETPAN URINAL WASHHANDBASIN WCSEAT" },
            { "IfcSensor", "COSENSOR CO2SENSOR CONDUCTANCESENSOR CONTACTSENSOR FIRESENSOR FLOWSENSOR FROSTSENSOR GASSENSOR HEATSENSOR HUMIDITYSENSOR IDENTIFIERSENSOR IONCONCENTRATIONSENSOR LEVELSENSOR LIGHTSENSOR MOISTURESENSOR MOVEMENTSENSOR PHSENSOR PRESSURESENSOR RADIATIONSENSOR RADIOACTIVITYSENSOR SMOKESENSOR SOUNDSENSOR TEMPERATURESENSOR WINDSENSOR" },
            { "IfcSlab", "FLOOR ROOF LANDING BASESLAB" },
            { "IfcSolarDevice", "SOLARCOLLECTOR SOLARPANEL" },
            { "IfcSpaceHeater", "CONVECTOR RADIATOR" },
            { "IfcStair", "STRAIGHT_RUN_STAIR TWO_STRAIGHT_RUN_STAIR QUARTER_WINDING_STAIR QUARTER_TURN_STAIR HALF_WINDING_STAIR HALF_TURN_STAIR TWO_QUARTER_WINDING_STAIR TWO_QUARTER_TURN_STAIR THREE_QUARTER_WINDING_STAIR THREE_QUARTER_TURN_STAIR SPIRAL_STAIR DOUBLE_RETURN_STAIR CURVED_RUN_STAIR TWO_CURVED_RUN_STAIR" },
            { "IfcStairFlight", "STRAIGHT WINDER SPIRAL CURVED FREEFORM" },
            { "IfcSwitchingDevice", "CONTACTOR DIMMERSWITCH EMERGENCYSTOP KEYPAD MOMENTARYSWITCH SELECTORSWITCH STARTER SWITCHDISCONNECTOR TOGGLESWITCH" },
            { "IfcTank", "BASIN BREAKPRESSURE EXPANSION FEEDANDEXPANSION PRESSUREVESSEL STORAGE VESSEL" },
            { "IfcTransformer", "CURRENT FREQUENCY INVERTER RECTIFIER VOLTAGE" },
            { "IfcTransportElement", "ELEVATOR ESCALATOR MOVINGWALKWAY CRANEWAY LIFTINGGEAR" },
            { "IfcUnitaryEquipment", "AIRHANDLER AIRCONDITIONINGUNIT DEHUMIDIFIER SPLITSYSTEM ROOFTOPUNIT" },
            { "IfcValve", "AIRRELEASE ANTIVACUUM CHANGEOVER CHECK COMMISSIONING DIVERTING DRAWOFFCOCK DOUBLECHECK DOUBLEREGULATING FAUCET FLUSHING GASCOCK GASTAP ISOLATING MIXING PRESSUREREDUCING PRESSURERELIEF REGULATING SAFETYCUTOFF STEAMTRAP STOPCOCK" },
            { "IfcWall", "MOVABLE PARAPET PARTITIONING PLUMBINGWALL SHEAR SOLIDWALL STANDARD POLYGONAL ELEMENTEDWALL" },
            { "IfcWasteTerminal", "FLOORTRAP FLOORWASTE GULLYSUMP GULLYTRAP ROOFDRAIN WASTEDISPOSALUNIT WASTETRAP" },
            { "IfcWindow", "WINDOW SKYLIGHT LIGHTDOME" },
        };

        /// <summary>
        /// buildingSMART base quantity set per class: set name; Revit parameter = quantity name... Areas and volumes are the
        /// net ones: Revit's Area and Volume already leave openings out.
        /// </summary>
        public static readonly Dictionary<string, string> BaseQuantities = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "IfcBeam", "Qto_BeamBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcCableCarrierSegment", "Qto_CableCarrierSegmentBaseQuantities;Length=Length" },
            { "IfcCableSegment", "Qto_CableSegmentBaseQuantities;Length=Length" },
            { "IfcColumn", "Qto_ColumnBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcCovering", "Qto_CoveringBaseQuantities;Area=NetArea" },
            { "IfcCurtainWall", "Qto_CurtainWallQuantities;Length=Length;Area=NetSideArea" },
            { "IfcDoor", "Qto_DoorBaseQuantities;Area=Area;Perimeter=Perimeter" },
            { "IfcDuctFitting", "Qto_DuctFittingBaseQuantities;Length=Length;Area=OuterSurfaceArea" },
            { "IfcDuctSegment", "Qto_DuctSegmentBaseQuantities;Length=Length;Area=OuterSurfaceArea" },
            { "IfcFooting", "Qto_FootingBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcMember", "Qto_MemberBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcPile", "Qto_PileBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcPipeFitting", "Qto_PipeFittingBaseQuantities;Length=Length" },
            { "IfcPipeSegment", "Qto_PipeSegmentBaseQuantities;Length=Length" },
            { "IfcPlate", "Qto_PlateBaseQuantities;Area=NetArea;Volume=NetVolume;Perimeter=Perimeter" },
            { "IfcRailing", "Qto_RailingBaseQuantities;Length=Length" },
            { "IfcRoof", "Qto_RoofBaseQuantities;Area=NetArea" },
            { "IfcSlab", "Qto_SlabBaseQuantities;Length=Length;Area=NetArea;Volume=NetVolume;Perimeter=Perimeter" },
            { "IfcSpaceHeater", "Qto_SpaceHeaterBaseQuantities;Length=Length" },
            { "IfcStairFlight", "Qto_StairFlightBaseQuantities;Length=Length;Volume=NetVolume" },
            { "IfcWall", "Qto_WallBaseQuantities;Length=Length;Area=NetSideArea;Volume=NetVolume" },
            { "IfcWindow", "Qto_WindowBaseQuantities;Area=Area;Perimeter=Perimeter" },
        };

        /// <summary>The attributes after Tag of an occurrence of the class.</summary>
        public static string Tail(string cls, string predefined)
        {
            string p = "." + predefined + ".";
            switch (cls)
            {
                case "IfcDoor": case "IfcWindow": return "$,$," + p + ",.NOTDEFINED.,$";
                case "IfcStairFlight": return "$,$,$,$," + p;
                case "IfcMechanicalFastener": return "$,$," + p;
                case "IfcPile": return p + ",$";
                default: return p;
            }
        }

        /// <summary>The attributes after ElementType of the class's type object (IfcXxxType).</summary>
        public static string TypeTail(string cls, string predefined)
        {
            string p = "." + predefined + ".";
            switch (cls)
            {
                case "IfcDoor": case "IfcWindow": return p + ",.NOTDEFINED.,$,$";
                case "IfcFurniture": return ".NOTDEFINED.," + p;
                case "IfcMechanicalFastener": return p + ",$,$";
                default: return p;
            }
        }

        /// <summary>Default lines (written to the user file the first time, so it can be edited).</summary>
        public static readonly string[,] Defaults =
        {
            { "Cable Trays", "IfcCableCarrierSegment.CABLETRAYSEGMENT" }, { "Cable Tray Fittings", "IfcCableCarrierFitting" },
            { "Conduits", "IfcCableCarrierSegment.CONDUITSEGMENT" }, { "Conduit Fittings", "IfcCableCarrierFitting" },
            { "Ducts", "IfcDuctSegment.RIGIDSEGMENT" }, { "Flex Ducts", "IfcDuctSegment.FLEXIBLESEGMENT" }, { "Duct Fittings", "IfcDuctFitting" },
            { "Duct Accessories", "IfcDamper" }, { "Air Terminals", "IfcAirTerminal" },
            { "Pipes", "IfcPipeSegment.RIGIDSEGMENT" }, { "Flex Pipes", "IfcPipeSegment.FLEXIBLESEGMENT" }, { "Pipe Fittings", "IfcPipeFitting" },
            { "Pipe Accessories", "IfcValve" }, { "Plumbing Fixtures", "IfcSanitaryTerminal" }, { "Sprinklers", "IfcFireSuppressionTerminal.SPRINKLER" },
            { "Mechanical Equipment", "IfcUnitaryEquipment" },
            { "Lighting Fixtures", "IfcLightFixture" }, { "Lighting Devices", "IfcSwitchingDevice" },
            { "Electrical Fixtures", "IfcOutlet" }, { "Electrical Equipment", "IfcElectricDistributionBoard" },
            { "Fire Alarm Devices", "IfcAlarm" }, { "Communication Devices", "IfcCommunicationsAppliance" },
            { "Data Devices", "IfcCommunicationsAppliance" }, { "Telephone Devices", "IfcCommunicationsAppliance" },
            { "Security Devices", "IfcSensor" }, { "Nurse Call Devices", "IfcCommunicationsAppliance" },
            { "Walls", "IfcWall" }, { "Curtain Panels", "IfcPlate.CURTAIN_PANEL" }, { "Curtain Wall Mullions", "IfcMember.MULLION" },
            { "Floors", "IfcSlab.FLOOR" }, { "Roofs", "IfcRoof" }, { "Ceilings", "IfcCovering.CEILING" },
            { "Columns", "IfcColumn.COLUMN" }, { "Structural Columns", "IfcColumn.COLUMN" }, { "Structural Framing", "IfcBeam.BEAM" },
            { "Structural Foundations", "IfcFooting" }, { "Doors", "IfcDoor.DOOR" }, { "Windows", "IfcWindow.WINDOW" },
            { "Stairs", "IfcStair" }, { "Ramps", "IfcRamp" }, { "Railings", "IfcRailing" }, { "Furniture", "IfcFurniture" },
            { "Generic Models", "IfcBuildingElementProxy" },
            // 1.14.2 - seen as unmapped on the first real exports
            { "Pipe Insulations", "IfcCovering.INSULATION" }, { "Duct Insulations", "IfcCovering.INSULATION" }, { "Duct Linings", "IfcCovering.INSULATION" },
            { "Duct Placeholders", "IfcDuctSegment.RIGIDSEGMENT" }, { "Pipe Placeholders", "IfcPipeSegment.RIGIDSEGMENT" },
            { "MEP Fabrication Ductwork", "IfcDuctSegment" }, { "MEP Fabrication Pipework", "IfcPipeSegment" },
            { "MEP Fabrication Containment", "IfcCableCarrierSegment" }, { "MEP Fabrication Hangers", "IfcBuildingElementProxy" },
            { "Casework", "IfcFurniture" }, { "Furniture Systems", "IfcFurniture" }, { "Structural Stiffeners", "IfcPlate" },
            { "Structural Trusses", "IfcMember" }, { "Structural Beam Systems", "IfcBeam" }, { "Plumbing Equipment", "IfcUnitaryEquipment" },
            { "Specialty Equipment", "IfcBuildingElementProxy" }, { "Fire Protection", "IfcFireSuppressionTerminal" },
            // 1.14.3 - from the second real export
            { "Top Rails", "IfcRailing.HANDRAIL" }, { "Handrails", "IfcRailing.HANDRAIL" }, { "Runs", "IfcStairFlight" }, { "Landings", "IfcSlab.LANDING" },
            { "Supports", "IfcMember" }, { "Rooms", Skip }, { "Spaces", Skip }, { "Areas", Skip }, { "Center line", Skip },
            // 1.21.0 - 'Category | word': only when the family, type or element name holds the word; the first match counts
            { "Cable Trays | busbar", "IfcCableSegment.BUSBARSEGMENT" }, { "Cable Trays | ladder", "IfcCableCarrierSegment.CABLELADDERSEGMENT" },
            { "Cable Trays | trunking", "IfcCableCarrierSegment.CABLETRUNKINGSEGMENT" },
            { "Cable Tray Fittings | tee", "IfcCableCarrierFitting.TEE" }, { "Cable Tray Fittings | cross", "IfcCableCarrierFitting.CROSS" },
            { "Cable Tray Fittings | bend", "IfcCableCarrierFitting.BEND" }, { "Cable Tray Fittings | elbow", "IfcCableCarrierFitting.BEND" },
            { "Cable Tray Fittings | reducer", "IfcCableCarrierFitting.REDUCER" }, { "Cable Tray Fittings | transition", "IfcCableCarrierFitting.REDUCER" },
            { "Conduit Fittings | tee", "IfcCableCarrierFitting.TEE" }, { "Conduit Fittings | bend", "IfcCableCarrierFitting.BEND" },
            { "Conduit Fittings | elbow", "IfcCableCarrierFitting.BEND" },
            { "Duct Fittings | elbow", "IfcDuctFitting.BEND" }, { "Duct Fittings | bend", "IfcDuctFitting.BEND" }, { "Duct Fittings | tee", "IfcDuctFitting.JUNCTION" },
            { "Duct Fittings | cross", "IfcDuctFitting.JUNCTION" }, { "Duct Fittings | tap", "IfcDuctFitting.JUNCTION" },
            { "Duct Fittings | transition", "IfcDuctFitting.TRANSITION" }, { "Duct Fittings | reducer", "IfcDuctFitting.TRANSITION" },
            { "Duct Fittings | union", "IfcDuctFitting.CONNECTOR" }, { "Duct Fittings | coupling", "IfcDuctFitting.CONNECTOR" },
            { "Pipe Fittings | elbow", "IfcPipeFitting.BEND" }, { "Pipe Fittings | bend", "IfcPipeFitting.BEND" }, { "Pipe Fittings | tee", "IfcPipeFitting.JUNCTION" },
            { "Pipe Fittings | cross", "IfcPipeFitting.JUNCTION" }, { "Pipe Fittings | reducer", "IfcPipeFitting.TRANSITION" },
            { "Pipe Fittings | transition", "IfcPipeFitting.TRANSITION" }, { "Pipe Fittings | union", "IfcPipeFitting.CONNECTOR" },
            { "Pipe Fittings | coupling", "IfcPipeFitting.CONNECTOR" },
            { "Duct Accessories | silencer", "IfcDuctSilencer" }, { "Duct Accessories | attenuator", "IfcDuctSilencer" },
            { "Pipe Accessories | strainer", "IfcFilter.STRAINER" }, { "Pipe Accessories | meter", "IfcFlowMeter" },
            { "Electrical Equipment | transformer", "IfcTransformer" }, { "Electrical Equipment | generator", "IfcElectricGenerator" },
            { "Electrical Equipment | ups", "IfcElectricFlowStorageDevice.UPS" }, { "Electrical Equipment | battery", "IfcElectricFlowStorageDevice.BATTERY" },
            { "Electrical Equipment | switchboard", "IfcElectricDistributionBoard.SWITCHBOARD" }, { "Electrical Equipment | mcc", "IfcElectricDistributionBoard.MOTORCONTROLCENTRE" },
            { "Electrical Fixtures | socket", "IfcOutlet.POWEROUTLET" }, { "Electrical Fixtures | junction box", "IfcJunctionBox" },
            { "Fire Alarm Devices | detector", "IfcSensor.FIRESENSOR" }, { "Fire Alarm Devices | siren", "IfcAlarm.SIREN" },
            { "Air Terminals | diffuser", "IfcAirTerminal.DIFFUSER" }, { "Air Terminals | grille", "IfcAirTerminal.GRILLE" },
            { "Air Terminals | louvre", "IfcAirTerminal.LOUVRE" }, { "Air Terminals | louver", "IfcAirTerminal.LOUVRE" }, { "Air Terminals | register", "IfcAirTerminal.REGISTER" },
            { "Mechanical Equipment | heat recovery", "IfcAirToAirHeatRecovery" }, { "Mechanical Equipment | HRU", "IfcAirToAirHeatRecovery" }, { "Mechanical Equipment | HRV", "IfcAirToAirHeatRecovery" },
            { "Mechanical Equipment | fan coil", "IfcUnitaryEquipment" }, { "Mechanical Equipment | fancoil", "IfcUnitaryEquipment" },
            { "Mechanical Equipment | ahu", "IfcUnitaryEquipment.AIRHANDLER" }, { "Mechanical Equipment | fan", "IfcFan" }, { "Mechanical Equipment | pump", "IfcPump" },
            { "Mechanical Equipment | chiller", "IfcChiller" }, { "Mechanical Equipment | boiler", "IfcBoiler" }, { "Mechanical Equipment | tank", "IfcTank" },
        };

        private sealed class Rule { public string Category, Word, Class; public bool BuiltIn; }

        private readonly Dictionary<string, string> _map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Rule> _rules = new List<Rule>();
        public readonly List<string> Warnings = new List<string>();

        public IfcClassMap()
        {
            for (int i = 0; i < Defaults.GetLength(0); i++) Set(Defaults[i, 0], Defaults[i, 1], _rules);
        }

        /// <summary>One line: a category, or 'category | word' (goes to <paramref name="rules"/>).</summary>
        private void Set(string left, string value, List<Rule> rules)
        {
            int bar = left.IndexOf('|');
            if (bar < 0) { _map[left.Trim()] = value; return; }
            var r = new Rule { Category = left.Substring(0, bar).Trim(), Word = left.Substring(bar + 1).Trim(), Class = value };
            for (int i = 0; i < Defaults.GetLength(0) && !r.BuiltIn; i++)
                r.BuiltIn = Key(Defaults[i, 0]) == Key(left) && string.Equals(Defaults[i, 1], value, StringComparison.OrdinalIgnoreCase);
            if (r.Word.Length > 0) rules.Add(r);
        }

        /// <summary>The left side of a line with the spacing around '|' and the case taken out (for comparing lines).</summary>
        private static string Key(string left)
        {
            return string.Join("|", left.Split('|').Select(p => p.Trim())).ToLowerInvariant();
        }

        /// <summary>Defaults, then the user file on top (created with the defaults when missing).</summary>
        public static IfcClassMap Load(string path)
        {
            var map = new IfcClassMap();
            if (string.IsNullOrEmpty(path)) return map;
            try
            {
                if (!File.Exists(path))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, DefaultFileText(), new UTF8Encoding(false));
                    return map;
                }
                AppendMissingDefaults(path);
                int n = 0;
                var rules = new List<Rule>();                      // the file holds the default rules too, unless the user removed them (as comments)
                foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
                {
                    n++;
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.LastIndexOf('=');
                    if (eq <= 0) { map.Warnings.Add("Line " + n + " ignored (no '='): " + line); continue; }
                    string cat = line.Substring(0, eq).Trim(), cls = line.Substring(eq + 1).Trim();
                    if (string.Equals(cls, Skip, StringComparison.OrdinalIgnoreCase))
                    {
                        if (cat.IndexOf('|') >= 0) map.Warnings.Add("Line " + n + " ignored: Skip works for a whole category only: " + line);
                        else map._map[cat] = Skip;
                        continue;
                    }
                    string c, p, problem;
                    Split(cls, out c, out p, out problem);
                    if (problem.Length > 0) map.Warnings.Add("Line " + n + ": " + problem + " ('" + cat + "').");
                    map.Set(cat, p == NotDefined ? c : c + "." + p, rules);
                }
                map._rules.Clear();
                map._rules.AddRange(rules);
            }
            catch (Exception ex)
            {
                map.Warnings.Add("Mapping file not read (" + ex.Message + ") - defaults used.");
            }
            return map;
        }

        /// <summary>Default lines whose category the user file does not mention yet are appended (never changes existing lines).</summary>
        private static void AppendMissingDefaults(string path)
        {
            var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                string line = raw.Trim();
                if (line.StartsWith("#")) line = line.TrimStart('#').Trim();     // a commented-out line still counts as "decided"
                int eq = line.LastIndexOf('=');
                if (eq > 0) present.Add(Key(line.Substring(0, eq)));
            }
            var add = new StringBuilder();
            for (int i = 0; i < Defaults.GetLength(0); i++)
                if (!present.Contains(Key(Defaults[i, 0]))) add.AppendLine(Defaults[i, 0] + " = " + Defaults[i, 1]);
            if (add.Length > 0) File.AppendAllText(path, "# added with a later plugin version:" + Environment.NewLine + add, new UTF8Encoding(false));
        }

        public static string DefaultFileText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("# AVA Tools - Export to IFC: Element > Category = IFC class. Edit, save, export again.");
            sb.AppendLine("# IfcClass.PREDEFINEDTYPE also sets the predefined type, e.g. IfcCableCarrierSegment.CONDUITSEGMENT.");
            sb.AppendLine("# 'Category | word = IfcClass' applies when the family, type or element name holds the word (first match counts).");
            sb.AppendLine("# An element whose own Revit parameter 'Export to IFC As' names a supported class keeps that class.");
            sb.AppendLine("# Categories not listed become " + Proxy + ". '" + Skip + "' leaves a category out. Supported classes:");
            sb.AppendLine("#   " + string.Join(", ", Supported.Keys.OrderBy(k => k, StringComparer.Ordinal)));
            for (int i = 0; i < Defaults.GetLength(0); i++) sb.AppendLine(Defaults[i, 0] + " = " + Defaults[i, 1]);
            return sb.ToString();
        }

        /// <summary>The category is mapped to Skip: not exported at all.</summary>
        public bool IsSkipped(string category)
        {
            string c;
            return category != null && _map.TryGetValue(category.Trim(), out c) && c == Skip;
        }

        public const string NotDefined = "NOTDEFINED";

        /// <summary>Where an element's class came from.</summary>
        public enum ClassSource { Model, Word, Category, Unmapped }

        public struct ClassResult { public string Class, Predefined; public ClassSource Source; }

        /// <summary>
        /// The class of an element: its own Revit parameter "Export to IFC As", else a 'Category | word' line, else the
        /// category's line, else the proxy. A built-in word line steps back when the user gave the category another class.
        /// </summary>
        public ClassResult Resolve(string category, ElementModelData data, string name)
        {
            string c, p, problem;
            if (data != null && data.IfcClass.Length > 0)
            {
                Split(data.IfcClass, out c, out p, out problem);
                if (problem.Length == 0 || c != Proxy)
                {
                    string own = Predefined(c, data.IfcPredefined);
                    if (own != NotDefined) p = own;
                    if (p == NotDefined)
                    {
                        var r = Match(category, data, name, x => ClassPart(x.Class) == c);       // the words still tell a tee from a bend
                        string any;
                        if (r != null) Split(r.Class, out any, out p, out problem);
                    }
                    if (p == NotDefined) p = DefaultPredefined(category, c);
                    return new ClassResult { Class = c, Predefined = p, Source = ClassSource.Model };
                }
            }
            string line, cat = (category ?? "").Trim();
            bool mapped = _map.TryGetValue(cat, out line);
            if (!mapped || line == Skip) line = Proxy;
            Split(line, out c, out p, out problem);
            string categoryClass = c;
            Rule rule = Match(cat, data, name, x => !x.BuiltIn || categoryClass == ClassPart(DefaultLine(cat)));
            if (rule != null)
            {
                Split(rule.Class, out c, out p, out problem);
                return new ClassResult { Class = c, Predefined = p, Source = ClassSource.Word };
            }
            if (p == NotDefined) p = DefaultPredefined(cat, c);          // a line from an older mapping file has no predefined type yet
            return new ClassResult { Class = c, Predefined = p, Source = mapped ? ClassSource.Category : ClassSource.Unmapped };
        }

        /// <summary>The first 'Category | word' line that fits the element, or null.</summary>
        private Rule Match(string category, ElementModelData data, string name, Func<Rule, bool> allowed)
        {
            string cat = (category ?? "").Trim();
            foreach (var r in _rules)
                if (string.Equals(r.Category, cat, StringComparison.OrdinalIgnoreCase) && allowed(r) &&
                    (HasWord(data == null ? "" : data.Family, r.Word) || HasWord(data == null ? "" : data.Type, r.Word) || HasWord(name, r.Word))) return r;
            return null;
        }

        private static string DefaultLine(string category)
        {
            for (int i = 0; i < Defaults.GetLength(0); i++)
                if (string.Equals(Defaults[i, 0], (category ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) return Defaults[i, 1];
            return "";
        }

        private static string DefaultPredefined(string category, string cls)
        {
            string line = DefaultLine(category);
            return ClassPart(line) == cls && line.Length > cls.Length ? line.Substring(cls.Length + 1) : NotDefined;
        }

        private static string ClassPart(string line) { int dot = line.IndexOf('.'); return dot < 0 ? line : line.Substring(0, dot); }

        /// <summary>"IfcWallType.SHEAR" -> IfcWall + SHEAR. An unknown class gives the proxy, an unknown predefined type NOTDEFINED, each with a sentence.</summary>
        private static void Split(string text, out string cls, out string predefined, out string problem)
        {
            problem = "";
            text = text.Trim();
            int dot = text.IndexOf('.');
            string c = (dot < 0 ? text : text.Substring(0, dot)).Trim(), p = dot < 0 ? "" : text.Substring(dot + 1).Trim();
            foreach (string tail in new[] { "StandardCase", "ElementedCase" })          // IFC2x3 / IFC4 subclasses: the plain class
                if (!Supported.ContainsKey(c) && c.EndsWith(tail, StringComparison.OrdinalIgnoreCase)) c = c.Substring(0, c.Length - tail.Length);
            if (!Supported.ContainsKey(c) && c.EndsWith("Type", StringComparison.OrdinalIgnoreCase)) c = c.Substring(0, c.Length - 4);
            if (!Supported.ContainsKey(c))
            {
                cls = Proxy; predefined = NotDefined;
                problem = "'" + c + "' is not a supported IFC class - " + Proxy + " used";
                return;
            }
            cls = Canonical(c);
            predefined = Predefined(cls, p);
            if (p.Length > 0 && predefined == NotDefined && !p.Equals(NotDefined, StringComparison.OrdinalIgnoreCase))
                problem = "'" + p + "' is not a predefined type of " + cls + " - NOTDEFINED used";
        }

        private static string Predefined(string cls, string p)
        {
            p = (p ?? "").Trim().ToUpperInvariant();
            return p.Length > 0 && Array.IndexOf(Supported[cls].Split(' '), p) >= 0 ? p : NotDefined;
        }

        /// <summary>
        /// The word stands on its own in the text: "Tee" in "LadderHorizontal-Tee" and in "HorizontalTee", not in "Steel".
        /// A plural s is allowed. Case does not matter except that a capital inside a joined name starts a word.
        /// </summary>
        public static bool HasWord(string text, string word)
        {
            if (string.IsNullOrEmpty(text)) return false;
            for (int i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                if (i > 0 && char.IsLetter(text[i - 1]) && !(char.IsUpper(text[i]) && char.IsLower(text[i - 1]))) continue;
                int e = i + word.Length;
                if (e < text.Length && (text[e] == 's' || text[e] == 'S') && (e + 1 == text.Length || !char.IsLetter(text[e + 1]))) e++;
                if (e < text.Length && char.IsLetter(text[e]) && !(char.IsUpper(text[e]) && char.IsLower(text[e - 1]))) continue;
                return true;
            }
            return false;
        }

        public string ClassOf(string category) { return Resolve(category, null, null).Class; }

        /// <summary>Storey of an element: the level name in the first non-empty of these Element properties, else "".</summary>
        public static readonly string[] StoreyProperties = { "Level", "Reference Level", "Schedule Level", "Base Constraint" };

        public static string StoreyOf(IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            return LevelOf(sets).Name;
        }

        /// <summary>The element's level: name, Revit elevation (metres, Revit's own datum) and level IfcGUID when shown.</summary>
        public sealed class LevelInfo
        {
            public string Name = "";
            public double? Elevation;
            public string IfcGuid = "";
            /// <summary>The element's own "Bottom Elevation" / "Elevation from Level" (metres above the level), when shown.</summary>
            public double? Bottom, Above;
        }

        /// <summary>
        /// Level of an element. Navisworks shows the referenced level twice: as a reference in the Element tab
        /// ('Level "GF", #311') and as a tab of its own named like the parameter ("Level", "Reference Level", ...) with the
        /// level's Name, Elevation and IfcGUID. The Element property decides the name; the matching tab adds elevation and
        /// GUID; without the Element property the tab alone is used.
        /// </summary>
        public static LevelInfo LevelOf(IEnumerable<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets)
        {
            var list = sets as IList<KeyValuePair<string, List<KeyValuePair<string, string>>>> ?? sets.ToList();
            var element = list.FirstOrDefault(t => string.Equals(t.Key, "Element", StringComparison.OrdinalIgnoreCase)).Value;
            foreach (string name in StoreyProperties)
            {
                string level = element == null ? "" : LevelName(Value(element, name));
                var tab = LevelTab(list, name);
                if (level.Length == 0 && tab != null && string.Equals(Value(tab, "Category"), "Levels", StringComparison.OrdinalIgnoreCase))
                    level = Value(tab, "Name").Trim();
                if (level.Length == 0) continue;
                var info = new LevelInfo { Name = level, Bottom = Metres(element, "Bottom Elevation"), Above = Metres(element, "Elevation from Level") };
                if (tab != null && string.Equals(Value(tab, "Name").Trim(), level, StringComparison.Ordinal))
                {
                    ParsedQuantity q;
                    if (QuantityParser.TryParse(Value(tab, "Elevation"), out q) && q.Kind == QuantityKind.Length && !q.IsBare) info.Elevation = q.Si;
                    info.IfcGuid = Value(tab, "IfcGUID").Trim();
                }
                return info;
            }
            var source = list.FirstOrDefault(t => t.Key == SourceRules.Tab).Value;         // an IFC file's own storey, from the tree
            return new LevelInfo { Name = source == null ? "" : Value(source, SourceRules.Storey).Trim() };
        }

        private static double? Metres(List<KeyValuePair<string, string>> tab, string name)
        {
            ParsedQuantity q;
            return tab != null && QuantityParser.TryParse(Value(tab, name), out q) && q.Kind == QuantityKind.Length && !q.IsBare ? q.Si : (double?)null;
        }

        private static List<KeyValuePair<string, string>> LevelTab(IList<KeyValuePair<string, List<KeyValuePair<string, string>>>> sets, string parameter)
        {
            string compact = parameter.Replace(" ", "");
            foreach (var t in sets)
                if (string.Equals(t.Key, parameter, StringComparison.OrdinalIgnoreCase) || string.Equals(t.Key, compact, StringComparison.OrdinalIgnoreCase)) return t.Value;
            return null;
        }

        private static string Value(List<KeyValuePair<string, string>> props, string name)
        {
            foreach (var p in props)
                if (string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Value)) return p.Value;
            return "";
        }

        private static readonly System.Text.RegularExpressions.Regex LevelReference =
            new System.Text.RegularExpressions.Regex("Level\\s+\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        /// <summary>
        /// The level name in a Revit level reference as Navisworks shows it - 'Level "1H", #1235625' or
        /// 'LcRevitElement(Level "GF", #311)' - so one storey per level name, not per Revit element id (1.14.1 wrote
        /// 'Level "FGL", #987093' and 'Level "FGL", #987132' as two storeys). Plain text is kept as it is.
        /// </summary>
        public static string LevelName(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "";
            var m = LevelReference.Match(value);
            return (m.Success ? m.Groups[1].Value : value).Trim();
        }

        /// <summary>True when the category has a line (default or file); false = it falls to the proxy unmapped.</summary>
        public bool IsMapped(string category)
        {
            return category != null && _map.ContainsKey(category.Trim());
        }

        /// <summary>The class in the schema's spelling (IFCWALL -> IfcWall); an unknown one as given.</summary>
        public static string CanonicalName(string cls)
        {
            if (Supported.ContainsKey(cls)) return Canonical(cls);
            foreach (string tail in new[] { "StandardCase", "ElementedCase" })
                if (cls.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && Supported.ContainsKey(cls.Substring(0, cls.Length - tail.Length)))
                    return Canonical(cls.Substring(0, cls.Length - tail.Length)) + tail;
            return cls;
        }

        private static string Canonical(string cls)
        {
            return Supported.Keys.First(k => string.Equals(k, cls, StringComparison.OrdinalIgnoreCase));
        }
    }
}
