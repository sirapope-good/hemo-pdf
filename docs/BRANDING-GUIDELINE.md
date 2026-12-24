# Branding Guideline (DbBrandingStore — อนาคต)

ปัจจุบันใช้ `JsonFileBrandingStore` อ่านจาก `assets/branding/{tenantCode}.json`

## เมื่อต้องการเชื่อม Hemopro DB

1. สร้าง `DbBrandingStore` ใน Hemopro (ไม่ใช่ใน Hemo-PDF) หรือ microservice แยก
2. Implement `IBrandingStore` ที่ query ตาราง `CustomerBranding`
3. สลับ DI ใน `AddHemoPdf()` — ไม่ต้องแก้ `ConfigurableHeaderSection`

## โครงสร้าง JSON (อ้างอิง)

ดู `assets/branding/tenant-demo-a.json` / `local.json`

```json
"style": {
  "primaryFontFamily": "Sarabun",
  "accentColor": "#1a5276",
  "sectionHeaderBackground": "#C0C0FF"
}
```

- `sectionHeaderBackground` — สี fill ของ column / section header ทุก widget report ของ tenant (ว่าง = ใช้ค่า default ของแต่ละ layout เช่น ThaiUr `#C0C0FF`)
- แก้ใน **Report Studio** (หน้าแรก → แท็บ “เปิดใช้ตาม tenant” → “สีหัวตาราง / หัวข้อรายงานของ tenant”; HEM-1074 Phase 8 — ย้ายมาจาก HemoAdmin) ผ่าน `GET /api/hprp/branding?tenant=` / `PUT /api/hprp/branding/style?tenant=` (Studio admin + `EnableHprpStudioWrite`) หรือ `PUT /api/branding/style` ของ Hemo-PDF (tenant ของ request; เฉพาะ Studio admin — HemoAdmin platform admin — เหมือน `PUT /api/hprp/branding/style`) — HemoAdmin แสดงเป็นลิงก์ไป Studio เท่านั้น

## Level 3 Header Override

ลงทะเบียน class ใน `Hemo.Pdf.Sections/Headers/Customers/` และเพิ่มใน `SectionResolver` registry:

```csharp
(tenantCode: "hospital-x", templateId: "*", typeof(HospitalXHeaderSection))
```
