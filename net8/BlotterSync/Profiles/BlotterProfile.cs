using AutoMapper;
using BlotterSync.DTOs;
using BlotterSync.Models;
using static BlotterSync.DTOs.BlotterRecordDTOs;
using static BlotterSync.DTOs.ResidentDTOs;

namespace BlotterSync.Profiles
{
    public class BlotterProfile : Profile
    {
        public BlotterProfile()
        {
            CreateMap<BlotterRecord, BlotterRecordDTO>()
                .ForMember(dto => dto.VerifiedAtUtc, options => options.MapFrom(record => AsUtc(record.Details == null ? null : record.Details.VerifiedAtUtc)))
                .ForMember(dto => dto.VerifiedByOfficerId, options => options.MapFrom(record => record.Details!.VerifiedByOfficerId))
                .ForMember(dto => dto.ArchivedAtUtc, options => options.MapFrom(record => AsUtc(record.Details == null ? null : record.Details.ArchivedAtUtc)))
                .ForMember(dto => dto.StatusBeforeArchive, options => options.MapFrom(record => record.Details!.StatusBeforeArchive))
                .ForMember(dto => dto.Coordinates, options => options.Ignore());
            CreateMap<CreateBlotterRecordDTO, BlotterRecord>();
            CreateMap<UpdateBlotterRecordDTO, BlotterRecord>();
            CreateMap<Resident, ResidentDTO>();
            CreateMap<CreateResidentDTO, Resident>();
        }
        private static DateTime? AsUtc(DateTime? value) => value == null ? null : DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);
    }
}