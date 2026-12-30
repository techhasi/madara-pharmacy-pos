namespace Madara.Service
{
    /// <summary>
    /// Made-up price list for --seed-demo. Product and maker names are only there to look familiar;
    /// prices, pack sizes and pairings are sample values, not real shop data.
    /// </summary>
    internal static class DemoCatalogue
    {
        // name | generic | maker | form | selling price per unit in cents
        // form: T tablet, C capsule, S syrup/liquid, I inhaler/injection, K sachet, O cream, D drops/spray, B other pack
        // flags after the form: 3 = Schedule III, N = non-returnable, * = fast moving
        public static readonly string[] Rows =
        {
            // pain and fever
            "Panadol 500mg|Paracetamol|GSK|T*|400", "Paracetamol SPMC 500mg|Paracetamol|SPMC|T*|250", "Panadol Extra|Paracetamol + Caffeine|GSK|T*|800",
            "Paracetamol 650mg|Paracetamol|Astron|T|600", "Ibuprofen 200mg|Ibuprofen|SPMC|T*|350", "Brufen 400mg|Ibuprofen|Abbott|T|900",
            "Diclofenac 50mg|Diclofenac sodium|SPMC|T|300", "Voltaren 50mg|Diclofenac sodium|Novartis|T|2800", "Diclofenac SR 100mg|Diclofenac sodium|Astron|T|900",
            "Aceclofenac 100mg|Aceclofenac|Cipla|T|1500", "Naproxen 250mg|Naproxen|Getz|T|1200", "Mefenamic Acid 500mg|Mefenamic acid|SPMC|T*|500",
            "Ponstan 500mg|Mefenamic acid|Pfizer|T|1800", "Aspirin 75mg|Aspirin|SPMC|T*|200", "Aspirin 300mg|Aspirin|SPMC|T|300",
            "Celecoxib 200mg|Celecoxib|Getz|C|3200", "Etoricoxib 90mg|Etoricoxib|Sun Pharma|T|4500", "Tramadol 50mg|Tramadol|Sun Pharma|C3|2500",
            "Tramadol + Paracetamol|Tramadol + Paracetamol|Getz|T3|3800", "Orphenadrine + Paracetamol|Orphenadrine + Paracetamol|Astron|T|1100",
            // antibiotics and anti-infectives
            "Amoxicillin 250mg caps|Amoxicillin|SPMC|C*|700", "Amoxicillin 500mg caps|Amoxicillin|SPMC|C*|1300", "Amoxil 500mg|Amoxicillin|GSK|C|3500",
            "Augmentin 625mg|Amoxicillin + Clavulanic acid|GSK|T|9800", "Co-amoxiclav 375mg|Amoxicillin + Clavulanic acid|Sun Pharma|T|5200",
            "Cloxacillin 250mg|Cloxacillin|SPMC|C|900", "Flucloxacillin 500mg|Flucloxacillin|Cipla|C|2800", "Cephalexin 500mg|Cefalexin|SPMC|C|2500",
            "Cefuroxime 250mg|Cefuroxime|Glenmark|T|6500", "Cefuroxime 500mg|Cefuroxime|Glenmark|T|11500", "Cefixime 200mg|Cefixime|Cipla|T|6800",
            "Azithromycin 250mg|Azithromycin|Getz|T|5500", "Azithromycin 500mg|Azithromycin|Getz|T|9500", "Clarithromycin 500mg|Clarithromycin|Sun Pharma|T|9800",
            "Erythromycin 250mg|Erythromycin|SPMC|T|1100", "Doxycycline 100mg|Doxycycline|SPMC|C|900", "Ciprofloxacin 500mg|Ciprofloxacin|Cipla|T|2200",
            "Levofloxacin 500mg|Levofloxacin|Glenmark|T|5800", "Metronidazole 200mg|Metronidazole|SPMC|T*|250", "Metronidazole 400mg|Metronidazole|SPMC|T|450",
            "Nitrofurantoin 100mg|Nitrofurantoin|Getz|C|1600", "Co-trimoxazole 480mg|Co-trimoxazole|SPMC|T|500", "Acyclovir 400mg|Aciclovir|Cipla|T|3200",
            "Fluconazole 150mg|Fluconazole|Getz|C|8500", "Albendazole 400mg|Albendazole|SPMC|T|3000", "Mebendazole 100mg|Mebendazole|SPMC|T|600",
            // diabetes
            "Metformin 500mg|Metformin|SPMC|T*|300", "Metformin 850mg|Metformin|Cipla|T|600", "Glucophage 500mg|Metformin|Merck|T*|900",
            "Metformin XR 1g|Metformin|Getz|T|1800", "Gliclazide 40mg|Gliclazide|SPMC|T|500", "Gliclazide 80mg|Gliclazide|SPMC|T*|700",
            "Diamicron MR 60mg|Gliclazide|Servier|T|3800", "Glimepiride 2mg|Glimepiride|Sun Pharma|T|1100", "Sitagliptin 50mg|Sitagliptin|Getz|T|5200",
            "Sitagliptin + Metformin 50/500|Sitagliptin + Metformin|Getz|T|5800", "Vildagliptin 50mg|Vildagliptin|Glenmark|T|3400",
            "Empagliflozin 10mg|Empagliflozin|Glenmark|T|7800", "Pioglitazone 15mg|Pioglitazone|Cipla|T|1400",
            "Mixtard 30/70 vial|Human insulin|Novo Nordisk|IN|245000", "Actrapid vial|Human insulin|Novo Nordisk|IN|238000",
            // heart and blood pressure
            "Losartan 25mg|Losartan potassium|Sun Pharma|T|700", "Losartan 50mg|Losartan potassium|SPMC|T*|900", "Losartan + HCT 50/12.5|Losartan + Hydrochlorothiazide|Getz|T|1600",
            "Telmisartan 40mg|Telmisartan|Glenmark|T|1800", "Valsartan 80mg|Valsartan|Novartis|T|4200", "Enalapril 5mg|Enalapril|SPMC|T|350",
            "Captopril 25mg|Captopril|SPMC|T|400", "Amlodipine 5mg|Amlodipine|SPMC|T*|500", "Amlodipine 10mg|Amlodipine|Cipla|T|900",
            "Nifedipine SR 20mg|Nifedipine|SPMC|T|600", "Atenolol 50mg|Atenolol|SPMC|T*|400", "Bisoprolol 2.5mg|Bisoprolol|Merck|T|1200",
            "Metoprolol 50mg|Metoprolol|Sun Pharma|T|900", "Carvedilol 6.25mg|Carvedilol|Sun Pharma|T|1100", "Frusemide 40mg|Furosemide|SPMC|T|300",
            "Hydrochlorothiazide 25mg|Hydrochlorothiazide|SPMC|T|350", "Spironolactone 25mg|Spironolactone|Cipla|T|900", "Atorvastatin 10mg|Atorvastatin|SPMC|T*|700",
            "Atorvastatin 20mg|Atorvastatin|Getz|T*|1400", "Rosuvastatin 10mg|Rosuvastatin|Glenmark|T|2200", "Clopidogrel 75mg|Clopidogrel|Cipla|T|1500",
            "Isosorbide Mononitrate 30mg|Isosorbide mononitrate|Cipla|T|800", "GTN 0.5mg tablets|Glyceryl trinitrate|Abbott|TN|900",
            // stomach
            "Omeprazole 20mg|Omeprazole|SPMC|C*|600", "Esomeprazole 20mg|Esomeprazole|Getz|C|1800", "Esomeprazole 40mg|Esomeprazole|Getz|C|2900",
            "Pantoprazole 40mg|Pantoprazole|Sun Pharma|T|2100", "Famotidine 20mg|Famotidine|SPMC|T*|500", "Domperidone 10mg|Domperidone|SPMC|T*|400",
            "Motilium 10mg|Domperidone|J&J|T|2200", "Metoclopramide 10mg|Metoclopramide|SPMC|T|300", "Ondansetron 4mg|Ondansetron|Cipla|T|2600",
            "Loperamide 2mg|Loperamide|Astron|C|600", "Bisacodyl 5mg|Bisacodyl|SPMC|T|300", "Hyoscine 10mg|Hyoscine butylbromide|Astron|T|900",
            "Buscopan 10mg|Hyoscine butylbromide|Sanofi|T|2500", "Simethicone 80mg|Simeticone|Astron|T|700", "Digene tablets|Antacid|Abbott|T*|600",
            "ENO sachet|Sodium bicarbonate + Citric acid|GSK|K*|5000", "ORS Jeewani orange|Oral rehydration salts|SPMC|K*|4000",
            "ORS Electroral|Oral rehydration salts|FDC|K|5500", "Lactulose 100ml|Lactulose|Abbott|S|68000", "Gaviscon liquid 200ml|Alginate antacid|Reckitt|S|145000",
            "Mist Mag Trisilicate 200ml|Magnesium trisilicate|SPMC|S|28000", "Probiotic sachet|Saccharomyces boulardii|Getz|K|14000",
            // allergy, cough, breathing
            "Cetirizine 10mg|Cetirizine|SPMC|T*|400", "Loratadine 10mg|Loratadine|Astron|T|700", "Fexofenadine 120mg|Fexofenadine|Sanofi|T|2800",
            "Desloratadine 5mg|Desloratadine|Getz|T|1600", "Chlorpheniramine 4mg|Chlorphenamine|SPMC|T*|150", "Piriton 4mg|Chlorphenamine|GSK|T|400",
            "Montelukast 10mg|Montelukast|Cipla|T|3200", "Prednisolone 5mg|Prednisolone|SPMC|T|350", "Salbutamol 2mg|Salbutamol|SPMC|T|250",
            "Salbutamol inhaler 100mcg|Salbutamol|Cipla|IN*|78000", "Ventolin inhaler|Salbutamol|GSK|IN|135000", "Beclomethasone inhaler 100mcg|Beclometasone|Cipla|IN|112000",
            "Seretide 25/125 inhaler|Salmeterol + Fluticasone|GSK|IN|345000", "Budecort 200 inhaler|Budesonide|Cipla|IN|165000",
            "Salbutamol respirator solution|Salbutamol|GSK|SN|52000", "Samahan sachet|Herbal remedy|Link Natural|K*|3500",
            "Peyawa sachet|Herbal remedy|Link Natural|K|3000", "Corex cough syrup 100ml|Cough expectorant|Pfizer|S*|42000",
            "Benadryl syrup 100ml|Diphenhydramine|J&J|S|48000", "Bromhexine syrup 100ml|Bromhexine|Astron|S|26000", "Ambroxol syrup 100ml|Ambroxol|Getz|S|39000",
            "Dextromethorphan syrup 100ml|Dextromethorphan|Astron|S|34000", "Cetirizine syrup 60ml|Cetirizine|Astron|S|29000",
            "Vicks VapoRub 50g|Camphor + Menthol|P&G|B*|78000", "Strepsils lozenges 8s|Antiseptic lozenges|Reckitt|B*|36000",
            "Xylometazoline nasal drops|Xylometazoline|Novartis|D|38000", "Saline nasal spray|Sodium chloride|Cipla|D|54000",
            // children's liquids
            "Paracetamol syrup 120mg 60ml|Paracetamol|SPMC|S*|16000", "Panadol syrup 100ml|Paracetamol|GSK|S*|42000", "Ibuprofen suspension 100ml|Ibuprofen|Astron|S|33000",
            "Amoxicillin suspension 125mg|Amoxicillin|SPMC|SN*|24000", "Augmentin syrup 228mg|Amoxicillin + Clavulanic acid|GSK|SN|132000",
            "Cephalexin suspension 125mg|Cefalexin|SPMC|SN|36000", "Azithromycin suspension 200mg|Azithromycin|Getz|SN|58000",
            "Domperidone suspension 30ml|Domperidone|Astron|S|24000", "Zinc syrup 100ml|Zinc sulfate|Getz|S|32000", "Gripe water 130ml|Herbal gripe water|Woodward's|S|38000",
            // vitamins and supplements
            "Vitamin C 100mg chewable|Ascorbic acid|SPMC|T*|300", "Vitamin C 500mg|Ascorbic acid|Astron|T*|900", "Vitamin B complex|Vitamin B complex|SPMC|T*|200",
            "Neurobion|Vitamin B1 + B6 + B12|Merck|T*|1800", "Folic Acid 1mg|Folic acid|SPMC|T|150", "Ferrous Sulphate|Ferrous sulfate|SPMC|T|200",
            "Calcium + Vitamin D3|Calcium carbonate + D3|Getz|T*|1200", "Vitamin D3 1000IU|Colecalciferol|Astron|T|1500", "Vitamin D3 50000IU|Colecalciferol|Getz|C|9500",
            "Zinc 20mg|Zinc sulfate|Astron|T|600", "Omega 3 fish oil|Omega-3|Seven Seas|C|3500", "Vitamin E 400IU|Tocopherol|Astron|C|2200",
            "Centrum multivitamin|Multivitamin|GSK|T|4800", "Evion 400|Vitamin E|Merck|C|2600", "Becosules capsules|Multivitamin B and C|Pfizer|C|1400",
            "Multivitamin syrup 200ml|Multivitamin|Astron|S|52000", "Sustagen vanilla 400g|Nutritional supplement|Mead Johnson|B|285000",
            "Ensure vanilla 400g|Nutritional supplement|Abbott|B|395000", "Glucose powder 200g|Dextrose|Hemas|B|32000", "Viva 400g|Malt nutritional drink|GSK|B|115000",
            // nerves, sleep, others on prescription
            "Amitriptyline 10mg|Amitriptyline|SPMC|T3|350", "Amitriptyline 25mg|Amitriptyline|SPMC|T3|500", "Diazepam 5mg|Diazepam|SPMC|T3N|600",
            "Clonazepam 0.5mg|Clonazepam|Sun Pharma|T3N|1200", "Carbamazepine 200mg|Carbamazepine|SPMC|T3|700", "Gabapentin 300mg|Gabapentin|Sun Pharma|C3|3200",
            "Pregabalin 75mg|Pregabalin|Getz|C3|3800", "Sertraline 50mg|Sertraline|Cipla|T3|2400", "Thyroxine 50mcg|Levothyroxine|Abbott|T|500",
            "Thyroxine 100mcg|Levothyroxine|Abbott|T|800", "Carbimazole 5mg|Carbimazole|SPMC|T|500", "Allopurinol 100mg|Allopurinol|SPMC|T|600",
            "Tamsulosin 0.4mg|Tamsulosin|Cipla|C|2800", "Norethisterone 5mg|Norethisterone|Cipla|T|1500", "Mithuri oral pill|Levonorgestrel + Ethinylestradiol|FPA|TN|800",
            // skin, eye, ear
            "Betamethasone cream 15g|Betamethasone|Astron|O|22000", "Hydrocortisone cream 15g|Hydrocortisone|SPMC|O|18000", "Clotrimazole cream 20g|Clotrimazole|Astron|O*|24000",
            "Candid powder 100g|Clotrimazole|Glenmark|O|62000", "Miconazole cream 15g|Miconazole|SPMC|O|19000", "Fusidic acid cream 10g|Fusidic acid|Glenmark|O|48000",
            "Mupirocin ointment 5g|Mupirocin|GSK|O|52000", "Silver sulfadiazine cream 20g|Silver sulfadiazine|Cipla|O|34000", "Calamine lotion 100ml|Calamine|SPMC|O|21000",
            "Permethrin lotion 60ml|Permethrin|Astron|O|36000", "Diclofenac gel 30g|Diclofenac|Astron|O*|29000", "Volini spray 55g|Diclofenac spray|Sun Pharma|O|98000",
            "Iodex balm 40g|Pain balm|GSK|O|52000", "Siddhalepa balm 50g|Herbal balm|Hettigoda|O*|38000", "Vaseline jelly 100ml|Petroleum jelly|Unilever|O|45000",
            "E45 cream 125g|Emollient|Reckitt|O|165000", "Sunscreen SPF50 50g|Sunscreen|Hemas|O|185000", "Chloramphenicol eye drops|Chloramphenicol|SPMC|DN|16000",
            "Ciprofloxacin eye drops|Ciprofloxacin|Cipla|DN|26000", "Lubricant eye drops 10ml|Carmellose|Cipla|DN|68000", "Ear wax drops 10ml|Sodium bicarbonate|Astron|DN|24000",
            // first aid and devices
            "Elastoplast strips 10s|Adhesive plaster|Beiersdorf|BN*|14000", "Surgical spirit 100ml|Isopropyl alcohol|SPMC|B|18000", "Povidone iodine 60ml|Povidone iodine|Astron|B|32000",
            "Dettol liquid 110ml|Chloroxylenol|Reckitt|B*|36000", "Cotton wool 50g|Cotton|Hemas|BN|19000", "Gauze swabs pack|Gauze|Surgicare|BN|12000",
            "Crepe bandage 4in|Bandage|Surgicare|BN|28000", "Gauze bandage 2in|Bandage|Surgicare|BN|6000", "Micropore tape 1in|Surgical tape|3M|BN|22000",
            "Disposable syringe 5ml|Syringe|Surgicare|BN|3500", "Examination gloves pair|Gloves|Surgicare|BN|5000", "Face mask 3-ply 10s|Face mask|Surgicare|BN*|15000",
            "Hand sanitiser 60ml|Alcohol gel|Hemas|B|24000", "Digital thermometer|Thermometer|Omron|B|85000", "BP monitor digital|Blood pressure monitor|Omron|B|1250000",
            "Glucose test strips 50s|Glucometer strips|Accu-Chek|BN|395000", "Lancets 100s|Lancets|Accu-Chek|BN|110000", "Pregnancy test kit|hCG test|Hemas|BN|28000",
            "Hot water bag|Rubber bag|Surgicare|B|95000",
            // baby, hygiene, personal care
            "Baby Cheramy soap 75g|Baby soap|Hemas|B*|14000", "Baby Cheramy cologne 100ml|Baby cologne|Hemas|B|42000", "Baby Cheramy cream 100ml|Baby cream|Hemas|B|48000",
            "Johnson's baby powder 200g|Baby powder|J&J|B|68000", "Johnson's baby oil 100ml|Baby oil|J&J|B|58000", "Pampers medium 10s|Diapers|P&G|B*|98000",
            "Baby wipes 80s|Wet wipes|Hemas|BN|52000", "Feeding bottle 250ml|Feeding bottle|Pigeon|BN|145000", "Lactogen 1 400g|Infant formula|Nestle|BN|182000",
            "Nan Pro 2 400g|Follow-up formula|Nestle|BN|235000", "Nappy rash cream 30g|Zinc oxide|Astron|O|38000", "Fems sanitary napkins 10s|Sanitary napkins|Hemas|BN*|36000",
            "Signal toothpaste 120g|Toothpaste|Unilever|B|29000", "Sensodyne 75g|Toothpaste|GSK|B|68000", "Listerine 250ml|Mouthwash|J&J|B|98000",
            "Toothbrush soft|Toothbrush|Unilever|BN|18000", "Adult diapers large 10s|Adult diapers|Hemas|BN|265000",
            // more everyday lines
            "Cinnarizine 25mg|Cinnarizine|Astron|T|500", "Betahistine 16mg|Betahistine|Abbott|T|1800", "Tranexamic Acid 500mg|Tranexamic acid|Cipla|T|3600",
            "Vitamin K 10mg|Phytomenadione|Astron|T|900", "Ranitidine syrup 100ml|Ranitidine|Astron|S|31000", "Salbutamol syrup 100ml|Salbutamol|SPMC|S|19000",
            "Iron syrup 200ml|Ferrous ammonium citrate|Hemas|S|46000", "Eucalyptus oil 30ml|Eucalyptus oil|Hettigoda|B|27000",
            "Mosquito repellent cream 50g|Insect repellent|Hemas|O|22000", "Lip balm 4g|Lip balm|Unilever|O|34000", "Aloe vera gel 100ml|Aloe vera|Link Natural|O|48000",
            "Nebuliser mask child|Nebuliser mask|Surgicare|BN|45000", "Urine container|Specimen container|Surgicare|BN|4000",
            "Cotton buds 100s|Cotton buds|Hemas|BN|16000", "Instant cold pack|Cold pack|Surgicare|BN|39000",
        };
    }
}
