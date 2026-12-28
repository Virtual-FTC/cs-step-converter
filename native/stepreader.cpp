// Reads the geometry of a STEP file with OpenCASCADE. It walks the assembly tree and writes, for every solid:
//   parts/part_N.stl  its triangles, in the CAD's own axes, in millimetres
//   parts.json        its names, assembly path, volume, bounding box, inertia axes and round faces (CadPart in Model.cs)
//
// Only step_read is called from outside (StepGeometry.cs).
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <exception>
#include <filesystem>
#include <fstream>
#include <map>
#include <set>
#include <sstream>
#include <string>
#include <vector>

#include <BRepAdaptor_Surface.hxx>
#include <BRepBndLib.hxx>
#include <BRepGProp.hxx>
#include <BRepMesh_IncrementalMesh.hxx>
#include <BRep_Tool.hxx>
#include <Bnd_Box.hxx>
#include <GProp_GProps.hxx>
#include <GProp_PrincipalProps.hxx>
#include <Message.hxx>
#include <Message_Messenger.hxx>
#include <Poly_Triangulation.hxx>
#include <STEPCAFControl_Reader.hxx>
#include <Standard_Failure.hxx>
#include <Standard_Version.hxx>
#include <TDF_Label.hxx>
#include <TDataStd_Name.hxx>
#include <TDocStd_Document.hxx>
#include <TopExp_Explorer.hxx>
#include <TopoDS.hxx>
#include <XCAFApp_Application.hxx>
#include <XCAFDoc_DocumentTool.hxx>
#include <XCAFDoc_ShapeTool.hxx>
#include <gp_Cylinder.hxx>

#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif

namespace fs = std::filesystem;

namespace {

constexpr size_t MaxCylinders = 40;  // per solid, the biggest ones
constexpr int MaxDepth = 60;         // of assemblies in assemblies

struct Cylinder { double radius; gp_Dir axis; gp_Pnt point; double area; };

/// A solid as it was drawn. Robots use the same screw hundreds of times, so all the slow work is done once for each different solid.
struct Drawn {
    std::vector<gp_Pnt> points;  // three for each triangle
    double volume = 0, area = 0;
    gp_Pnt center;
    bool hasInertia = false;
    gp_Dir inertiaAxes[3];
    double inertiaMoments[3] = {0, 0, 0};
    std::vector<Cylinder> cylinders;
    Bnd_Box box;
};

struct Reader {
    fs::path out;
    double linear = 0.5, angular = 0.35;
    std::map<const void*, Drawn> drawn;
    std::vector<std::string> parts;  // the JSON of each
    std::ostringstream log;

    // ---------------------------------------------------------------- text

    static std::string quoted(const std::string& s) {
        std::string r = "\"";
        for (unsigned char c : s) {
            if (c == '"' || c == '\\') { r += '\\'; r += static_cast<char>(c); }
            else if (c < 0x20) { char b[8]; std::snprintf(b, sizeof b, "\\u%04x", c); r += b; }
            else r += static_cast<char>(c);
        }
        return r + "\"";
    }

    static std::string number(double v) {
        if (!std::isfinite(v)) return "0";
        std::ostringstream s;
        s.imbue(std::locale::classic());
        s.precision(15);
        s << (v == 0 ? 0.0 : v);  // no "-0"
        return s.str();
    }

    static double rounded(double v, double steps) { return std::round(v * steps) / steps; }

    template <class T> static std::string xyz(const T& p) {
        return "[" + number(rounded(p.X(), 1e5)) + "," + number(rounded(p.Y(), 1e5)) + "," + number(rounded(p.Z(), 1e5)) + "]";
    }

    static std::string nameOf(const TDF_Label& label) {
        occ::handle<TDataStd_Name> name;
        if (label.IsNull() || !label.FindAttribute(TDataStd_Name::GetID(), name)) return "";
        const TCollection_ExtendedString& text = name->Get();
        std::vector<char> buffer(static_cast<size_t>(text.LengthOfCString()) + 1, 0);
        Standard_PCharacter p = buffer.data();
        text.ToUTF8CString(p);
        return buffer.data();
    }

    /// Some CAD programs call every placed part "NAUO12". That says nothing, so its drawing's name is used.
    static bool placeholder(const std::string& s) {
        return s.empty() || (s.rfind("NAUO", 0) == 0 && s.size() > 4 && std::all_of(s.begin() + 4, s.end(), [](unsigned char c) { return c >= '0' && c <= '9'; }));
    }

    /// Parts are found by their path, so two in the same assembly can't have the same name: Wheel, Wheel001, Wheel002.
    static std::string unique(const std::string& name, std::set<std::string>& taken) {
        std::string free = name;
        for (int i = 1; !taken.insert(free).second; i++) {
            char number[16];
            std::snprintf(number, sizeof number, "%03d", i);
            free = name + number;
        }
        return free;
    }

    // ---------------------------------------------------------------- geometry

    const Drawn& draw(const TopoDS_Shape& solid) {
        const void* key = solid.TShape().get();
        auto known = drawn.find(key);
        if (known != drawn.end()) return known->second;

        Drawn d;
        BRepMesh_IncrementalMesh mesher(solid, linear, false, angular, false);
        for (TopExp_Explorer f(solid, TopAbs_FACE); f.More(); f.Next()) {
            const TopoDS_Face& face = TopoDS::Face(f.Current());
            TopLoc_Location at;
            occ::handle<Poly_Triangulation> mesh = BRep_Tool::Triangulation(face, at);
            if (!mesh.IsNull()) {
                const gp_Trsf move = at.Transformation();
                const bool flipped = face.Orientation() == TopAbs_REVERSED;
                for (int i = 1; i <= mesh->NbTriangles(); i++) {
                    int a, b, c;
                    mesh->Triangle(i).Get(a, b, c);
                    if (flipped) std::swap(b, c);
                    for (int n : {a, b, c}) d.points.push_back(mesh->Node(n).Transformed(move));
                }
            }
            addCylinder(face, d.cylinders);
        }
        std::stable_sort(d.cylinders.begin(), d.cylinders.end(), [](const Cylinder& a, const Cylinder& b) { return a.area > b.area; });
        if (d.cylinders.size() > MaxCylinders) d.cylinders.resize(MaxCylinders);

        GProp_GProps volume, surface;
        BRepGProp::VolumeProperties(solid, volume);
        BRepGProp::SurfaceProperties(solid, surface);
        d.volume = std::abs(volume.Mass());
        d.area = surface.Mass();
        d.center = volume.CentreOfMass();
        BRepBndLib::AddOptimal(solid, d.box, false, false);
        if (d.volume > 1e-9) {
            GProp_PrincipalProps p = volume.PrincipalProperties();
            d.inertiaAxes[0] = p.FirstAxisOfInertia();
            d.inertiaAxes[1] = p.SecondAxisOfInertia();
            d.inertiaAxes[2] = p.ThirdAxisOfInertia();
            p.Moments(d.inertiaMoments[0], d.inertiaMoments[1], d.inertiaMoments[2]);
            d.hasInertia = true;
        }
        return drawn.emplace(key, std::move(d)).first->second;
    }

    static void addCylinder(const TopoDS_Face& face, std::vector<Cylinder>& all) {
        BRepAdaptor_Surface surface(face, false);
        if (surface.GetType() != GeomAbs_Cylinder) return;
        const gp_Cylinder c = surface.Cylinder();
        // a cylinder is often split into two halves: count it once
        for (const Cylinder& o : all)
            if (std::abs(o.radius - c.Radius()) < 1e-3 && std::abs(o.axis.Dot(c.Axis().Direction())) > 0.9999 && o.point.Distance(c.Location()) < 1e-3) return;
        GProp_GProps area;
        BRepGProp::SurfaceProperties(face, area);
        all.push_back({c.Radius(), c.Axis().Direction(), c.Location(), area.Mass()});
    }

    /// The box around the solid where it is placed. Turned by quarter turns, the box just turns along; otherwise it is worked out again.
    static Bnd_Box boxOf(const Drawn& d, const TopoDS_Shape& placed, const gp_Trsf& move) {
        if (!d.box.IsVoid()) {
            bool quarterTurns = true;
            for (int r = 1; r <= 3; r++)
                for (int c = 1; c <= 3; c++) {
                    const double v = std::abs(move.Value(r, c));
                    if (v > 1e-9 && std::abs(v - 1) > 1e-9) quarterTurns = false;
                }
            if (quarterTurns) return d.box.Transformed(move);
        }
        Bnd_Box box;
        BRepBndLib::AddOptimal(placed, box, false, false);
        return box;
    }

    void addSolid(const TopoDS_Shape& solid, const std::string& label, const std::vector<std::string>& path) {
        const gp_Trsf move = solid.Location().Transformation();
        const Drawn& d = draw(solid.Located(TopLoc_Location()));
        if (d.points.empty()) { log << "Could not make triangles for " << label << "\n"; return; }

        const std::string stl = "parts/part_" + std::to_string(parts.size()) + ".stl";
        writeStl(out / fs::u8path(stl), d, move);

        Bnd_Box box = boxOf(d, solid, move);
        double lo[3], hi[3];
        box.SetGap(0);
        box.Get(lo[0], lo[1], lo[2], hi[0], hi[1], hi[2]);

        std::string j = "{\"id\":" + std::to_string(parts.size()) + ",\"label\":" + quoted(label) + ",\"path\":[";
        for (size_t i = 0; i < path.size(); i++) j += (i ? "," : "") + quoted(path[i]);
        j += "],\"stl\":" + quoted(stl) + ",\"triangles\":" + std::to_string(d.points.size() / 3);
        j += ",\"volume\":" + number(rounded(d.volume, 1e3)) + ",\"area\":" + number(rounded(d.area, 1e3));
        j += ",\"bboxMin\":[" + number(lo[0]) + "," + number(lo[1]) + "," + number(lo[2]) + "]";
        j += ",\"bboxMax\":[" + number(hi[0]) + "," + number(hi[1]) + "," + number(hi[2]) + "]";
        j += ",\"centerOfMass\":" + xyz(d.center.Transformed(move));
        if (d.hasInertia) {
            j += ",\"inertiaAxes\":[";
            for (int i = 0; i < 3; i++) j += (i ? "," : "") + xyz(d.inertiaAxes[i].Transformed(move));
            j += "],\"inertiaMoments\":[";
            for (int i = 0; i < 3; i++) j += (i ? "," : "") + number(rounded(d.inertiaMoments[i], 1e3));
            j += "]";
        }
        j += ",\"cylinders\":[";
        for (size_t i = 0; i < d.cylinders.size(); i++) {
            const Cylinder& c = d.cylinders[i];
            j += std::string(i ? "," : "") + "{\"radius\":" + number(rounded(c.radius, 1e4)) + ",\"axis\":" + xyz(c.axis.Transformed(move)) +
                 ",\"point\":" + xyz(c.point.Transformed(move)) + ",\"area\":" + number(rounded(c.area, 1e3)) + "}";
        }
        parts.push_back(j + "]}");
    }

    static void writeStl(const fs::path& file, const Drawn& d, const gp_Trsf& move) {
        const uint32_t count = static_cast<uint32_t>(d.points.size() / 3);
        std::vector<char> data(84 + size_t(count) * 50, 0);
        std::memcpy(data.data(), "RobotImporter", 13);
        std::memcpy(data.data() + 80, &count, 4);
        char* at = data.data() + 84;
        for (size_t i = 0; i < d.points.size(); i += 3, at += 50) {
            gp_Pnt p[3];
            for (int k = 0; k < 3; k++) p[k] = d.points[i + k].Transformed(move);
            gp_Vec n = gp_Vec(p[0], p[1]).Crossed(gp_Vec(p[0], p[2]));
            if (n.Magnitude() > 1e-12) n.Normalize(); else n = gp_Vec(0, 0, 0);
            float f[12] = {float(n.X()), float(n.Y()), float(n.Z())};
            for (int k = 0; k < 3; k++) { f[3 + k * 3] = float(p[k].X()); f[4 + k * 3] = float(p[k].Y()); f[5 + k * 3] = float(p[k].Z()); }
            std::memcpy(at, f, sizeof f);
        }
        std::ofstream s(file, std::ios::binary);
        s.write(data.data(), static_cast<std::streamsize>(data.size()));
        s.close();
        if (!s) throw std::runtime_error("Could not write " + file.u8string());
    }

    // ---------------------------------------------------------------- the assembly tree

    void walk(const TDF_Label& label, const TopLoc_Location& parent, const std::vector<std::string>& path, std::set<std::string>& taken) {
        if (path.size() > MaxDepth) return;
        TDF_Label drawing = label;
        TopLoc_Location at = parent;
        std::string name = nameOf(label);
        if (XCAFDoc_ShapeTool::IsReference(label)) {
            XCAFDoc_ShapeTool::GetReferredShape(label, drawing);
            at = parent * XCAFDoc_ShapeTool::GetLocation(label);
            if (placeholder(name)) name = nameOf(drawing);
        }
        name = unique(name.empty() ? "Part" : name, taken);

        if (XCAFDoc_ShapeTool::IsAssembly(drawing)) {
            std::vector<std::string> inside = path;
            inside.push_back(name);
            std::set<std::string> takenInside;
            NCollection_Sequence<TDF_Label> children;
            XCAFDoc_ShapeTool::GetComponents(drawing, children);
            for (int i = 1; i <= children.Length(); i++) walk(children.Value(i), at, inside, takenInside);
            return;
        }

        const TopoDS_Shape shape = XCAFDoc_ShapeTool::GetShape(drawing);
        if (shape.IsNull()) return;
        std::vector<TopoDS_Shape> solids;
        for (TopExp_Explorer s(shape.Moved(at), TopAbs_SOLID); s.More(); s.Next()) solids.push_back(s.Current());
        if (solids.empty()) { log << "No solids in " << name << " (skipped: surfaces only)\n"; return; }
        if (solids.size() == 1) { addSolid(solids[0], name, path); return; }
        std::vector<std::string> inside = path;
        inside.push_back(name);
        for (size_t i = 0; i < solids.size(); i++) addSolid(solids[i], name + "#" + std::to_string(i + 1), inside);
    }

    void read(const char* step) {
        Message::DefaultMessenger()->ChangePrinters().Clear();  // OpenCASCADE's own messages mean nothing to a team
        fs::create_directories(out / "parts");

        occ::handle<TDocStd_Document> doc;
        XCAFApp_Application::GetApplication()->NewDocument("BinXCAF", doc);
        STEPCAFControl_Reader reader;
        reader.SetNameMode(true);
        reader.SetColorMode(false);
        reader.SetLayerMode(false);
        reader.SetPropsMode(false);
        if (reader.ReadFile(step) != IFSelect_RetDone) throw std::runtime_error("The STEP file is damaged, or it isn't a STEP file.");
        if (!reader.Transfer(doc)) throw std::runtime_error("The shapes in the STEP file could not be read.");

        NCollection_Sequence<TDF_Label> roots;
        XCAFDoc_DocumentTool::ShapeTool(doc->Main())->GetFreeShapes(roots);
        std::set<std::string> taken;
        for (int i = 1; i <= roots.Length(); i++) walk(roots.Value(i), TopLoc_Location(), {}, taken);
        doc->Close();

        std::ofstream json(out / "parts.json", std::ios::binary);
        json << "{\"source\":" << quoted(step) << ",\"units\":\"mm\",\"parts\":[\n";
        for (size_t i = 0; i < parts.size(); i++) json << parts[i] << (i + 1 < parts.size() ? ",\n" : "\n");
        json << "]}\n";
        json.close();
        if (!json) throw std::runtime_error("Could not write " + (out / "parts.json").u8string());
        std::ofstream(out / "log.txt", std::ios::binary) << "OpenCASCADE " << OCC_VERSION_COMPLETE << "\n" << log.str() << parts.size() << " solids\n";
    }
};

}  // namespace

/// Reads a STEP file into a folder. Paths are UTF-8. Returns how many solids it has, or -1 with the reason in `error`.
EXPORT int step_read(const char* step, const char* folder, double linearDeflection, double angularDeflection, char* error, int errorSize) {
    std::string problem;
    try {
        Reader r;
        r.out = fs::u8path(folder);
        r.linear = linearDeflection;
        r.angular = angularDeflection;
        r.read(step);
        return static_cast<int>(r.parts.size());
    }
    catch (const Standard_Failure& e) { problem = std::string("OpenCASCADE: ") + e.what(); }
    catch (const std::exception& e) { problem = e.what(); }
    catch (...) { problem = "unknown error"; }
    if (error != nullptr && errorSize > 0) std::snprintf(error, static_cast<size_t>(errorSize), "%s", problem.c_str());
    return -1;
}
